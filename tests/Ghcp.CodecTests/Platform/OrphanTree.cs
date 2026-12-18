using System.Diagnostics;
using System.Globalization;
using Ghcp.Platform;

namespace Ghcp.CodecTests.Platform;

/// <summary>
/// A root process that starts an intermediate one, which starts a long-lived holder and exits. The holder
/// therefore escapes the parent-PID walk: its parent is already gone when the root is killed. The holder
/// keeps the root's stdout/stderr handles open and leaves them only when the test creates the release file.
/// The root writes its marker only after the intermediate has exited, and the holder writes its readiness
/// marker only after seeing that marker, so a test never depends on timing. The done marker is written
/// after the holder released the pipes, and the holder's process exit bounds the cleanup that follows.
/// </summary>
internal sealed class OrphanTree : IAsyncDisposable
{
    private const string ReadyFile = "ready";
    private const string ParentExitedFile = "parent-exited";
    private const string HolderPidFile = "holder.pid";
    private const string ReleaseFile = "release";
    private const string DoneFile = "done";
    private const string LeaveFile = "leave";

    private readonly FileSystemWatcher _watcher;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string _fileName;
    private readonly string[] _arguments;
    private Task<ExternalProcessResult>? _run;

    private OrphanTree(string directory, string fileName, string[] arguments)
    {
        Directory = directory;
        _fileName = fileName;
        _arguments = arguments;
        _watcher = new FileSystemWatcher(directory);
        _watcher.Created += (_, args) =>
        {
            if (string.Equals(args.Name, ReadyFile, StringComparison.Ordinal))
            {
                _ready.TrySetResult();
            }
            else if (string.Equals(args.Name, DoneFile, StringComparison.Ordinal))
            {
                _done.TrySetResult();
            }
        };
        _watcher.EnableRaisingEvents = true;
    }

    public string Directory { get; }

    public Task<ExternalProcessResult> Run => _run ?? throw new InvalidOperationException("the tree has not started");

    public bool DescendantExited => _done.Task.IsCompleted;

    public static OrphanTree Create(string directory, bool rootOutlivesDeadline)
    {
        bool windows = OperatingSystem.IsWindows();
        string holder = Path.Combine(directory, windows ? "holder.ps1" : "holder.sh");
        string intermediate = Path.Combine(directory, windows ? "intermediate.cmd" : "intermediate.sh");
        string root = Path.Combine(directory, windows ? "root.cmd" : "root.sh");
        if (windows)
        {
            WriteWindowsScripts(holder, intermediate, root, rootOutlivesDeadline);
            return new OrphanTree(directory, Path.Combine(Environment.SystemDirectory, "cmd.exe"), ["/d", "/c", root]);
        }

        WriteUnixScripts(holder, intermediate, root, rootOutlivesDeadline);
        return new OrphanTree(directory, "/bin/sh", [root]);
    }

    public async Task StartAsync(IExternalProcessLauncher launcher, TimeSpan deadline, CancellationToken ct)
    {
        _run = launcher.RunAsync(_fileName, _arguments, deadline, ct);
        await _ready.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
    }

    public async Task ReleaseAsync(CancellationToken ct)
    {
        File.WriteAllText(Path.Combine(Directory, ReleaseFile), string.Empty);
        await _done.Task.WaitAsync(ct);
    }

    public async Task StopAsync()
    {
        try
        {
            // A root that is still running (an assertion failed before the deadline advanced) leaves on
            // this marker instead of waiting for its poll loop to end, and the holder stops holding the
            // pipes. The owning test deletes the directory after this returns.
            File.WriteAllText(Path.Combine(Directory, LeaveFile), string.Empty);
            File.WriteAllText(Path.Combine(Directory, ReleaseFile), string.Empty);
            if (_ready.Task.IsCompleted)
            {
                try
                {
                    await _done.Task.WaitAsync(TimeSpan.FromSeconds(10));
                }
                catch (TimeoutException)
                {
                }

                await WaitForHolderExitAsync();
            }
        }
        finally
        {
            _watcher.Dispose();
        }
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    private async Task WaitForHolderExitAsync()
    {
        string pidPath = Path.Combine(Directory, HolderPidFile);
        if (!File.Exists(pidPath))
        {
            return;
        }

        int pid = int.Parse(File.ReadAllText(pidPath), NumberStyles.None, CultureInfo.InvariantCulture);
        Process holder;
        try
        {
            holder = Process.GetProcessById(pid);
        }
        catch (ArgumentException)
        {
            return;
        }
        catch (InvalidOperationException)
        {
            return;
        }

        using (holder)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                await holder.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }
    }

    private static void WriteWindowsScripts(string holder, string intermediate, string root, bool rootOutlivesDeadline)
    {
        ExecutableScript.Write(holder, string.Join("\r\n",
        [
            "$directory = $PSScriptRoot",
            $"[System.IO.File]::WriteAllText((Join-Path $directory '{HolderPidFile}'), [string]$PID)",
            $"while (-not [System.IO.File]::Exists((Join-Path $directory '{ParentExitedFile}'))) {{ Start-Sleep -Milliseconds 20 }}",
            $"[System.IO.File]::WriteAllText((Join-Path $directory '{ReadyFile}'), 'ready')",
            $"while (-not [System.IO.File]::Exists((Join-Path $directory '{ReleaseFile}'))) {{ Start-Sleep -Milliseconds 20 }}",
            $"[System.IO.File]::WriteAllText((Join-Path $directory '{DoneFile}'), 'done')",
            "",
        ]));
        ExecutableScript.Write(intermediate, string.Join("\r\n",
        [
            "@echo off",
            "start /b \"\" \"%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"%~sdp0holder.ps1\"",
            "exit /b 0",
            "",
        ]));
        ExecutableScript.Write(root, rootOutlivesDeadline
            ? string.Join("\r\n",
            [
                "@echo off",
                "start /wait /b \"\" cmd /d /c \"%~sdp0intermediate.cmd\"",
                $"echo root>\"%~sdp0{ParentExitedFile}\"",
                ":wait",
                $"if exist \"%~sdp0{LeaveFile}\" exit /b 0",
                "ping -n 2 127.0.0.1 >nul",
                "goto wait",
                "",
            ])
            : string.Join("\r\n",
            [
                "@echo off",
                "start /wait /b \"\" cmd /d /c \"%~sdp0intermediate.cmd\"",
                $"echo root>\"%~sdp0{ParentExitedFile}\"",
                "exit /b 0",
                "",
            ]));
    }

    private static void WriteUnixScripts(string holder, string intermediate, string root, bool rootOutlivesDeadline)
    {
        ExecutableScript.Write(holder, string.Join("\n",
        [
            "#!/bin/sh",
            "directory=$(dirname \"$0\")",
            $"printf '%s' \"$$\" > \"$directory/{HolderPidFile}\"",
            $"while [ ! -f \"$directory/{ParentExitedFile}\" ]; do sleep 0.02; done",
            $"echo ready > \"$directory/{ReadyFile}\"",
            $"while [ ! -f \"$directory/{ReleaseFile}\" ]; do sleep 0.2; done",
            $"echo done > \"$directory/{DoneFile}\"",
            "",
        ]));
        ExecutableScript.Write(intermediate, string.Join("\n",
        [
            "#!/bin/sh",
            "directory=$(dirname \"$0\")",
            "\"$directory/holder.sh\" &",
            "exit 0",
            "",
        ]));
        ExecutableScript.Write(root, rootOutlivesDeadline
            ? string.Join("\n",
            [
                "#!/bin/sh",
                "directory=$(dirname \"$0\")",
                "\"$directory/intermediate.sh\"",
                $"echo root > \"$directory/{ParentExitedFile}\"",
                $"while [ ! -f \"$directory/{LeaveFile}\" ]; do sleep 0.2; done",
                "",
            ])
            : string.Join("\n",
            [
                "#!/bin/sh",
                "directory=$(dirname \"$0\")",
                "\"$directory/intermediate.sh\"",
                $"echo root > \"$directory/{ParentExitedFile}\"",
                "exit 0",
                "",
            ]));
    }
}
