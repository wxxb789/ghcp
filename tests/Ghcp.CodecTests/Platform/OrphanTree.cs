using System.Diagnostics;
using System.Globalization;
using Ghcp.Platform;

namespace Ghcp.CodecTests.Platform;

/// <summary>
/// Starts a root, an intermediate, and a holder that inherits stdout and stderr. The holder only
/// signals readiness after the root has waited for the intermediate to exit, so a tree walk from the
/// root cannot find the holder. In the root-exits-first case the holder also waits for the root to exit.
/// </summary>
internal sealed class OrphanTree : IAsyncDisposable
{
    private const string ReadyFile = "ready";
    private const string ParentExitedFile = "parent-exited";
    private const string RootPidFile = "root.pid";
    private const string HolderPidFile = "holder.pid";
    private const string ReleaseFile = "release";
    private const string DoneFile = "done";
    private const string LeaveFile = "leave";
    private const int StartupSeconds = 10;
    private const int SafetySeconds = 45;
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(StartupSeconds);
    private static readonly TimeSpan CooperativeStopTimeout = TimeSpan.FromSeconds(1);

    private readonly FileSystemWatcher _watcher;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string _fileName;
    private readonly string[] _arguments;
    private readonly TimerObservingFakeTimeProvider _clock;
    private CancellationTokenSource? _launcherCts;
    private Task<ExternalProcessResult>? _run;
    private Process? _windowsHolder;

    private OrphanTree(string directory, string fileName, string[] arguments, TimerObservingFakeTimeProvider clock)
    {
        Directory = directory;
        _fileName = fileName;
        _arguments = arguments;
        _clock = clock;
        _watcher = new FileSystemWatcher(directory) { NotifyFilter = NotifyFilters.FileName };
        _watcher.Created += OnMarker;
        _watcher.Renamed += OnMarker;
        _watcher.EnableRaisingEvents = true;
    }

    public string Directory { get; }

    public Task<ExternalProcessResult> Run => _run ?? throw new InvalidOperationException("the tree has not started");

    public bool DescendantExited => MarkerExists(DoneFile, _done);

    public static OrphanTree Create(string directory, bool rootOutlivesDeadline, TimerObservingFakeTimeProvider clock)
    {
        if (OperatingSystem.IsWindows())
        {
            string root = Path.Combine(directory, "root.ps1");
            WriteWindowsScripts(directory, root, rootOutlivesDeadline);
            string powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            return new OrphanTree(directory, powershell, ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", root], clock);
        }

        string unixRoot = Path.Combine(directory, "root.sh");
        WriteUnixScripts(directory, unixRoot, rootOutlivesDeadline);
        return new OrphanTree(directory, "/bin/sh", [unixRoot], clock);
    }

    public async Task StartAsync(IExternalProcessLauncher launcher, TimeSpan deadline, CancellationToken ct)
    {
        DateTime startedAt = TimeProvider.System.GetUtcNow().UtcDateTime;
        _launcherCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _run = launcher.RunAsync(_fileName, _arguments, deadline, _launcherCts.Token);
        ct.ThrowIfCancellationRequested();
        await WaitForMarkerAsync(ReadyFile, _ready, ct);
        if (OperatingSystem.IsWindows())
        {
            _windowsHolder = OpenWindowsHolder(startedAt);
        }
    }

    public async Task ReleaseAsync(CancellationToken ct)
    {
        File.WriteAllText(Path.Combine(Directory, ReleaseFile), string.Empty);
        await WaitForMarkerAsync(DoneFile, _done, ct);
    }

    public async Task StopAsync()
    {
        using FileSystemWatcher watcher = _watcher;
        using Process? holder = _windowsHolder;
        using CancellationTokenSource? launcherCts = _launcherCts;
        if (_run is not { } run || launcherCts is null)
        {
            return;
        }

        try
        {
            File.WriteAllText(Path.Combine(Directory, LeaveFile), string.Empty);
            File.WriteAllText(Path.Combine(Directory, ReleaseFile), string.Empty);
        }
        finally
        {
            try
            {
                await StopRunAsync(run, launcherCts);
            }
            finally
            {
                await WaitForHolderAsync(holder);
            }
        }
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    private void OnMarker(object sender, FileSystemEventArgs args)
    {
        TaskCompletionSource? signal = args.Name switch
        {
            ReadyFile => _ready,
            DoneFile => _done,
            _ => null,
        };
        signal?.TrySetResult();
    }

    private bool MarkerExists(string name, TaskCompletionSource signal)
    {
        if (signal.Task.IsCompleted)
        {
            return true;
        }

        if (!File.Exists(Path.Combine(Directory, name)))
        {
            return false;
        }

        signal.TrySetResult();
        return true;
    }

    private async Task WaitForMarkerAsync(string name, TaskCompletionSource signal, CancellationToken ct = default)
    {
        if (MarkerExists(name, signal))
        {
            return;
        }

        try
        {
            await signal.Task.WaitAsync(WaitTimeout, ct);
        }
        catch (TimeoutException exception)
        {
            if (!MarkerExists(name, signal))
            {
                throw new TimeoutException($"'{name}' was not published by the process tree", exception);
            }
        }
    }

    private Process OpenWindowsHolder(DateTime startedAt)
    {
        string path = Path.Combine(Directory, HolderPidFile);
        // The watcher can report the rename before Windows has closed the rename handle.
        using var reader = new StreamReader(File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        if (!int.TryParse(reader.ReadToEnd().AsSpan().Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int pid) || pid <= 0)
        {
            throw new InvalidOperationException($"'{path}' does not contain a process id");
        }

        Process holder = Process.GetProcessById(pid);
        try
        {
            // Pin this process before release, while the ready holder is still waiting for us.
            _ = holder.SafeHandle;
            if (holder.HasExited || holder.StartTime.ToUniversalTime() < startedAt.AddSeconds(-2)
                || !holder.ProcessName.Equals("powershell", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("the published process is not the Windows holder");
            }

            return holder;
        }
        catch
        {
            holder.Dispose();
            throw;
        }
    }

    private async Task StopRunAsync(Task<ExternalProcessResult> run, CancellationTokenSource launcherCts)
    {
        try
        {
            try
            {
                await run.WaitAsync(CooperativeStopTimeout);
                return;
            }
            catch (TimeoutException)
            {
            }

            if (!run.IsCompleted)
            {
                launcherCts.Cancel();

                // Cancellation can enter the kill grace even if readiness never advanced the fake clock.
                Task grace = _clock.WaitForTimerAsync(ChildProcessRunner.KillGrace);
                if (await Task.WhenAny(run, grace).WaitAsync(WaitTimeout) == grace)
                {
                    _clock.Advance(ChildProcessRunner.KillGrace);
                }
            }

            await run.WaitAsync(WaitTimeout);
        }
        catch (OperationCanceledException) when (launcherCts.IsCancellationRequested)
        {
            // The linked token stopped the launcher as intended.
        }
    }

    private async Task WaitForHolderAsync(Process? windowsHolder)
    {
        if (!MarkerExists(ReadyFile, _ready))
        {
            return;
        }

        await WaitForMarkerAsync(DoneFile, _done);
        if (windowsHolder is not null)
        {
            using var timeout = new CancellationTokenSource(WaitTimeout);
            await windowsHolder.WaitForExitAsync(timeout.Token);
        }
    }

    private static void WriteWindowsScripts(string directory, string root, bool rootOutlivesDeadline)
    {
        const string preamble = """
            $ErrorActionPreference = 'Stop'
            function Test-Marker([string] $name) {
                [System.IO.File]::Exists((Join-Path $PSScriptRoot $name))
            }
            function Set-Marker([string] $name) {
                [System.IO.File]::WriteAllText((Join-Path $PSScriptRoot $name), '')
            }
            function Wait-Until([int] $seconds, [scriptblock] $condition) {
                $clock = [System.Diagnostics.Stopwatch]::StartNew()
                while (-not (& $condition)) {
                    if ($clock.Elapsed.TotalSeconds -ge $seconds) { return $false }
                    Start-Sleep -Milliseconds 50
                }
                return $true
            }
            """;
        // On Windows PowerShell's .NET Framework, redirecting stdin makes Process.Start explicitly
        // pass the parent's unredirected stdout/stderr handles to the child, even without a console.
        const string launch = """
            function Start-ChildScript([string] $name) {
                $start = New-Object System.Diagnostics.ProcessStartInfo
                $start.FileName = Join-Path $PSHOME 'powershell.exe'
                $start.Arguments = '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + (Join-Path $PSScriptRoot $name) + '"'
                $start.UseShellExecute = $false
                $start.CreateNoWindow = $true
                $start.RedirectStandardInput = $true
                [System.Diagnostics.Process]::Start($start)
            }
            function Publish-Pid([string] $name, [int] $processId) {
                $path = Join-Path $PSScriptRoot $name
                [System.IO.File]::WriteAllText("$path.tmp", [string]$processId)
                [System.IO.File]::Move("$path.tmp", $path)
            }
            """;
        string waitForRootExit = rootOutlivesDeadline ? string.Empty : $$"""
            $rootId = [int][System.IO.File]::ReadAllText((Join-Path $PSScriptRoot '{{RootPidFile}}'))
            $root = $null
            try { $root = [System.Diagnostics.Process]::GetProcessById($rootId) } catch [System.ArgumentException] { }
            if ($null -ne $root) {
                try {
                    if (-not $root.WaitForExit({{StartupSeconds * 1000}})) { exit 1 }
                } finally { $root.Dispose() }
            }
            """;

        ExecutableScript.Write(Path.Combine(directory, "holder.ps1"), $$"""
            {{preamble}}
            function Released { (Test-Marker '{{ReleaseFile}}') -or -not [System.IO.Directory]::Exists($PSScriptRoot) }
            if (-not (Wait-Until {{StartupSeconds}} { (Test-Marker '{{ParentExitedFile}}') -or (Released) })) { exit 1 }
            if (Released) { exit 0 }
            {{waitForRootExit}}
            if (Released) { exit 0 }
            Set-Marker '{{ReadyFile}}'
            if (-not (Wait-Until {{SafetySeconds}} { Released })) { exit 1 }
            Set-Marker '{{DoneFile}}'
            """);
        ExecutableScript.Write(Path.Combine(directory, "intermediate.ps1"), $$"""
            $ErrorActionPreference = 'Stop'
            {{launch}}
            $holder = Start-ChildScript 'holder.ps1'
            try {
                Publish-Pid '{{HolderPidFile}}' $holder.Id
            } catch {
                if (-not $holder.HasExited) {
                    $holder.Kill()
                    if (-not $holder.WaitForExit({{StartupSeconds * 1000}})) { throw 'unpublished holder did not exit' }
                }
                throw
            } finally {
                $holder.StandardInput.Close()
                $holder.Dispose()
            }
            """);
        string waitForLeave = rootOutlivesDeadline
            ? $"if (-not (Wait-Until {SafetySeconds} {{ Test-Marker '{LeaveFile}' }})) {{ exit 1 }}"
            : string.Empty;
        ExecutableScript.Write(root, $$"""
            {{preamble}}
            {{launch}}
            Publish-Pid '{{RootPidFile}}' $PID
            $intermediate = Start-ChildScript 'intermediate.ps1'
            try {
                $intermediate.StandardInput.Close()
                if (-not $intermediate.WaitForExit({{StartupSeconds * 1000}}) -or $intermediate.ExitCode -ne 0) { exit 1 }
            } finally { $intermediate.Dispose() }
            Set-Marker '{{ParentExitedFile}}'
            {{waitForLeave}}
            exit 0
            """);
    }

    private static void WriteUnixScripts(string directory, string root, bool rootOutlivesDeadline)
    {
        const string preamble = """
            #!/bin/sh
            set -eu
            directory=${0%/*}
            """;
        const string wait = """
            if sleep 0.05 2>/dev/null; then
                interval=0.05
                ticks_per_second=20
            else
                interval=1
                ticks_per_second=1
            fi
            wait_until() {
                remaining=$(($1 * ticks_per_second))
                shift
                until "$@"; do
                    [ "$remaining" -gt 0 ] || return 1
                    remaining=$((remaining - 1))
                    sleep "$interval" || return 1
                done
            }
            """;
        const string publish = """
            publish_pid() {
                printf '%s\n' "$2" > "$directory/$1.tmp" && mv -f "$directory/$1.tmp" "$directory/$1"
            }
            """;
        string waitForRootExit = rootOutlivesDeadline ? string.Empty : $$"""
            read -r root_pid < "$directory/{{RootPidFile}}"
            root_exited_or_released() { ! kill -0 "$root_pid" 2>/dev/null || released; }
            wait_until {{StartupSeconds}} root_exited_or_released || exit 1
            """;

        ExecutableScript.Write(Path.Combine(directory, "holder.sh"), $$"""
            {{preamble}}
            {{wait}}
            released() { [ -f "$directory/{{ReleaseFile}}" ] || [ ! -d "$directory" ]; }
            parent_exited_or_released() { [ -f "$directory/{{ParentExitedFile}}" ] || released; }
            wait_until {{StartupSeconds}} parent_exited_or_released || exit 1
            if released; then exit 0; fi
            {{waitForRootExit}}
            if released; then exit 0; fi
            : > "$directory/{{ReadyFile}}"
            wait_until {{SafetySeconds}} released || exit 1
            # A zombie can keep its PID, but cannot hold the pipes or touch the directory.
            exec >/dev/null 2>&1
            : > "$directory/{{DoneFile}}"

            """);
        ExecutableScript.Write(Path.Combine(directory, "intermediate.sh"), $"""
            {preamble}
            exec "$directory/holder.sh" &
            exit 0

            """);
        string waitForLeave = rootOutlivesDeadline ? $$"""
            left() { [ -f "$directory/{{LeaveFile}}" ]; }
            wait_until {{SafetySeconds}} left || exit 1
            """ : string.Empty;
        ExecutableScript.Write(root, $$"""
            {{preamble}}
            {{publish}}
            {{wait}}
            publish_pid '{{RootPidFile}}' "$$"
            exec "$directory/intermediate.sh" &
            intermediate_pid=$!
            intermediate_exited() { ! kill -0 "$intermediate_pid" 2>/dev/null; }
            wait_until {{StartupSeconds}} intermediate_exited || exit 1
            wait "$intermediate_pid"
            : > "$directory/{{ParentExitedFile}}"
            {{waitForLeave}}
            exit 0

            """);
    }
}
