using System.Diagnostics;
using System.Globalization;
using Ghcp.Platform;

namespace Ghcp.CodecTests.Platform;

/// <summary>
/// The intermediate does not orphan the pipe holder until the test owns its cleanup. Readiness is
/// separate: it means the intermediate has exited and, in the root-exits-first case, so has the root.
/// </summary>
internal sealed class OrphanTree : IAsyncDisposable
{
    public const string ReleaseOutput = "orphan-holder-stdout-after-release";
    private const string ReadyFile = "ready";
    private const string ParentExitedFile = "parent-exited";
    private const string RootPidFile = "root.pid";
    private const string HolderPidFile = "holder.pid";
    private const string DoneFile = "done";
    private const string StopFile = "stop";
    private const string OwnedGate = "owned";
    private const string PrepareGate = "prepare";
    private const string ReleaseGate = "release";
    private const string LeaveGate = "leave";
    private const int StartupSeconds = 10;
    private const int SafetySeconds = 45;
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(StartupSeconds);
    private static readonly TimeSpan CooperativeStopTimeout = TimeSpan.FromSeconds(1);

    private readonly FileSystemWatcher _watcher;
    private readonly TaskCompletionSource _rootPublished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _holderPublished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _parentExited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Dictionary<string, Gate> _gates = new(StringComparer.Ordinal);
    private readonly string _fileName;
    private readonly string[] _arguments;
    private readonly TimerObservingFakeTimeProvider _clock;
    private readonly bool _rootOutlivesDeadline;
    private CancellationTokenSource? _launcherCts;
    private CancellationTokenRegistration _callerCancellation;
    private Task<ExternalProcessResult>? _run;
    private Task? _tracking;
    private Process? _root;
    private Process? _windowsHolder;
    private bool _windowsHolderExited;
    private int _stopped;

    private OrphanTree(string directory, string fileName, string[] arguments, bool rootOutlivesDeadline, TimerObservingFakeTimeProvider clock)
    {
        Directory = directory;
        _fileName = fileName;
        _arguments = arguments;
        _rootOutlivesDeadline = rootOutlivesDeadline;
        _clock = clock;
        _watcher = new FileSystemWatcher(directory) { NotifyFilter = NotifyFilters.FileName };
        _watcher.Created += OnMarker;
        _watcher.Renamed += OnMarker;
        try
        {
            foreach (string name in new[] { OwnedGate, PrepareGate, ReleaseGate, LeaveGate })
            {
                _gates.Add(name, new Gate(directory, name));
            }

            _watcher.EnableRaisingEvents = true;
        }
        catch
        {
            DisposeControls();
            throw;
        }
    }

    public string Directory { get; }

    public Task<ExternalProcessResult> Run => _run ?? throw new InvalidOperationException("the tree has not started");

    public bool DescendantExited => OperatingSystem.IsWindows()
        ? _windowsHolderExited || _windowsHolder?.HasExited == true
        : MarkerExists(DoneFile, _done);

    public static OrphanTree Create(string directory, bool rootOutlivesDeadline, TimerObservingFakeTimeProvider clock)
    {
        if (OperatingSystem.IsWindows())
        {
            string root = Path.Combine(directory, "root.ps1");
            WriteWindowsScripts(directory, root);
            string powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            return new OrphanTree(directory, powershell, ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", root], rootOutlivesDeadline, clock);
        }

        string unixRoot = Path.Combine(directory, "root.sh");
        WriteUnixScripts(directory, unixRoot);
        return new OrphanTree(directory, "/bin/sh", [unixRoot], rootOutlivesDeadline, clock);
    }

    public async Task StartAsync(IExternalProcessLauncher launcher, TimeSpan deadline, CancellationToken ct, Action? beforeReady = null)
    {
        ct.ThrowIfCancellationRequested();
        _launcherCts = new CancellationTokenSource();
        _run = launcher.RunAsync(_fileName, _arguments, deadline, _launcherCts.Token);

        // Cancelling the readiness wait must not kill the intermediate during the ownership handoff.
        // StopAsync still awaits the handoff before releasing the holder or cancelling the launcher.
        _tracking = TrackProcessesAsync();
        await _tracking.WaitAsync(ct);
        _callerCancellation = ct.Register(_launcherCts.Cancel);
        if (!_rootOutlivesDeadline)
        {
            _gates[LeaveGate].Open();
            await WaitForRootExitAsync(ct);
        }

        beforeReady?.Invoke();
        ct.ThrowIfCancellationRequested();
        _gates[PrepareGate].Open();
        await WaitForMarkerAsync(ReadyFile, _ready, ct);
    }

    public Task WaitForRootExitAsync(CancellationToken ct) =>
        (_root ?? throw new InvalidOperationException("the root has not been tracked"))
        .WaitForExitAsync(ct).WaitAsync(WaitTimeout, TimeProvider.System, ct);

    public async Task ReleaseAsync(CancellationToken ct)
    {
        _gates[ReleaseGate].Open();
        await WaitForMarkerAsync(DoneFile, _done, ct);
    }

    public async Task StopAsync()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0)
        {
            return;
        }

        using CancellationTokenSource? launcherCts = _launcherCts;
        using CancellationTokenRegistration callerCancellation = _callerCancellation;
        try
        {
            if (_run is not { } run || launcherCts is null)
            {
                return;
            }

            try
            {
                await _tracking!;
            }
            finally
            {
                File.WriteAllText(Path.Combine(Directory, StopFile), string.Empty);
                _gates[ReleaseGate].Open();
                _gates[PrepareGate].Open();
                _gates[LeaveGate].Open();
                // Without a pinned Windows holder, keep it under the intermediate for tree cancellation.
                if (!OperatingSystem.IsWindows() || _windowsHolder is not null)
                {
                    _gates[OwnedGate].Open();
                }

                try
                {
                    await WaitForHolderAsync();
                }
                finally
                {
                    try
                    {
                        await StopRunAsync(run, launcherCts);
                    }
                    finally
                    {
                        if (_root is not null)
                        {
                            await WaitForRootExitAsync(CancellationToken.None);
                        }
                    }
                }
            }
        }
        finally
        {
            _windowsHolder?.Dispose();
            _windowsHolder = null;
            _root?.Dispose();
            DisposeControls();
        }
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    private void DisposeControls()
    {
        _watcher.Dispose();
        foreach (Gate gate in _gates.Values)
        {
            gate.Dispose();
        }
    }

    private async Task TrackProcessesAsync()
    {
        Task holderPublished = WaitForStartupMarkerAsync(HolderPidFile, _holderPublished);
        try
        {
            await WaitForStartupMarkerAsync(RootPidFile, _rootPublished);
            _root = OpenPublishedProcess(RootPidFile);
        }
        finally
        {
            await holderPublished;
            if (OperatingSystem.IsWindows())
            {
                _windowsHolder = OpenPublishedProcess(HolderPidFile);
            }
        }

        _gates[OwnedGate].Open();
        await WaitForStartupMarkerAsync(ParentExitedFile, _parentExited);
    }

    private async Task WaitForStartupMarkerAsync(string name, TaskCompletionSource signal)
    {
        using var stop = new CancellationTokenSource();
        Task marker = WaitForMarkerAsync(name, signal, stop.Token);
        if (await Task.WhenAny(marker, Run) == Run && !MarkerExists(name, signal))
        {
            stop.Cancel();
            ExternalProcessResult result = await Run;
            throw new InvalidOperationException($"the root exited with {result.ExitCode} before publishing '{name}'");
        }

        await marker;
    }

    private Process OpenPublishedProcess(string name)
    {
        string path = Path.Combine(Directory, name);
        // A notification can arrive before Windows closes the rename handle.
        using var reader = new StreamReader(File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        string[] identity = reader.ReadToEnd().Trim().Split(' ');
        int pid = int.Parse(identity[0], CultureInfo.InvariantCulture);
        Process process = Process.GetProcessById(pid);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // Pin the instance before the intermediate can exit, and check against the start
                // time read by its creator, not the PID or process name alone.
                _ = process.SafeHandle;
                long startTicks = long.Parse(identity[1], CultureInfo.InvariantCulture);
                if (process.StartTime.ToUniversalTime().Ticks != startTicks)
                {
                    throw new InvalidOperationException($"'{path}' does not identify the launched process");
                }
            }

            // On Unix this shares the launcher's child wait state before it can dispose its Process.
            if (process.HasExited)
            {
                throw new InvalidOperationException($"the process in '{path}' exited during startup");
            }

            return process;
        }
        catch
        {
            process.Dispose();
            throw;
        }
    }

    private void OnMarker(object sender, FileSystemEventArgs args)
    {
        TaskCompletionSource? signal = args.Name switch
        {
            RootPidFile => _rootPublished,
            HolderPidFile => _holderPublished,
            ParentExitedFile => _parentExited,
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
            await signal.Task.WaitAsync(WaitTimeout, TimeProvider.System, ct);
        }
        catch (TimeoutException exception)
        {
            if (!MarkerExists(name, signal))
            {
                throw new TimeoutException($"'{name}' was not published by the process tree", exception);
            }
        }
    }

    private async Task StopRunAsync(Task<ExternalProcessResult> run, CancellationTokenSource launcherCts)
    {
        try
        {
            try
            {
                await run.WaitAsync(CooperativeStopTimeout, TimeProvider.System);
                return;
            }
            catch (TimeoutException)
            {
            }

            if (!run.IsCompleted)
            {
                long sequence = _clock.TimerSequence;
                launcherCts.Cancel();
                Task grace = _clock.WaitForTimerAsync(ChildProcessRunner.KillGrace, sequence);
                if (await Task.WhenAny(run, grace).WaitAsync(WaitTimeout, TimeProvider.System) == grace)
                {
                    _clock.Advance(ChildProcessRunner.KillGrace);
                }
            }

            await run.WaitAsync(WaitTimeout, TimeProvider.System);
        }
        catch (OperationCanceledException) when (launcherCts.IsCancellationRequested)
        {
            // The launcher token stopped the launcher as intended.
        }
    }

    private async Task WaitForHolderAsync()
    {
        if (_windowsHolder is not { } holder)
        {
            if (!OperatingSystem.IsWindows() && MarkerExists(HolderPidFile, _holderPublished))
            {
                // Unix waits for the holder to close its inherited pipes and acknowledge stop.
                // A numeric PID could already have been reused and is never used to signal it.
                await WaitForMarkerAsync(DoneFile, _done);
            }

            return;
        }

        using var timeout = new CancellationTokenSource(WaitTimeout, TimeProvider.System);
        Task exit = holder.WaitForExitAsync(timeout.Token);
        try
        {
            await exit.WaitAsync(CooperativeStopTimeout, TimeProvider.System);
        }
        catch (TimeoutException)
        {
            try
            {
                holder.Kill();
            }
            catch (InvalidOperationException) when (holder.HasExited)
            {
                // It exited before the kill reached the pinned handle.
            }

            await exit;
        }

        _windowsHolderExited = true;
    }

    private static void WriteWindowsScripts(string directory, string root)
    {
        string preamble = $$"""
            $ErrorActionPreference = 'Stop'
            function Set-Marker([string] $name) {
                [System.IO.File]::WriteAllText((Join-Path $PSScriptRoot $name), '')
            }
            function Wait-Gate([string] $name) {
                $gate = [System.Threading.EventWaitHandle]::OpenExisting(([System.IO.Path]::GetFileName($PSScriptRoot)) + '-' + $name)
                try {
                    if (-not $gate.WaitOne({{SafetySeconds * 1000}})) { throw "gate '$name' timed out" }
                } finally { $gate.Dispose() }
            }
            """;
        // Redirecting stdin on .NET Framework makes Process.Start explicitly pass stdout/stderr.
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
            function Publish-Pid([string] $name, [System.Diagnostics.Process] $process) {
                $path = Join-Path $PSScriptRoot $name
                [System.IO.File]::WriteAllText("$path.tmp", "$($process.Id) $($process.StartTime.ToUniversalTime().Ticks)")
                [System.IO.File]::Move("$path.tmp", $path)
            }
            """;
        ExecutableScript.Write(Path.Combine(directory, "holder.ps1"), $$"""
            {{preamble}}
            $stop = Join-Path $PSScriptRoot '{{StopFile}}'
            Wait-Gate '{{PrepareGate}}'
            if (-not [System.IO.File]::Exists($stop)) {
                Set-Marker '{{ReadyFile}}'
                Wait-Gate '{{ReleaseGate}}'
            }
            try {
                if (-not [System.IO.File]::Exists($stop)) { [Console]::WriteLine('{{ReleaseOutput}}') }
            } finally { Set-Marker '{{DoneFile}}' }
            """);
        ExecutableScript.Write(Path.Combine(directory, "intermediate.ps1"), $$"""
            {{preamble}}
            {{launch}}
            $holder = Start-ChildScript 'holder.ps1'
            try {
                $holder.StandardInput.Close()
                Publish-Pid '{{HolderPidFile}}' $holder
                Wait-Gate '{{OwnedGate}}'
                if ([System.IO.File]::Exists((Join-Path $PSScriptRoot '{{StopFile}}')) -and -not $holder.WaitForExit({{StartupSeconds * 1000}})) {
                    throw 'holder did not exit during handoff cleanup'
                }
            } catch {
                if (-not $holder.HasExited) {
                    $holder.Kill()
                    if (-not $holder.WaitForExit({{StartupSeconds * 1000}})) { throw 'unclaimed holder did not exit' }
                }
                throw
            } finally {
                $holder.Dispose()
            }
            """);
        ExecutableScript.Write(root, $$"""
            {{preamble}}
            {{launch}}
            Publish-Pid '{{RootPidFile}}' ([System.Diagnostics.Process]::GetCurrentProcess())
            $intermediate = Start-ChildScript 'intermediate.ps1'
            try {
                $intermediate.StandardInput.Close()
                if (-not $intermediate.WaitForExit({{SafetySeconds * 1000}}) -or $intermediate.ExitCode -ne 0) { exit 1 }
            } finally { $intermediate.Dispose() }
            Set-Marker '{{ParentExitedFile}}'
            Wait-Gate '{{LeaveGate}}'
            """);
    }

    private static void WriteUnixScripts(string directory, string root)
    {
        const string preamble = """
            #!/bin/sh
            set -eu
            directory=${0%/*}
            wait_gate() { read -r line < "$directory/$1"; }
            publish_pid() {
                printf '%s\n' "$2" > "$directory/$1.tmp" && mv -f "$directory/$1.tmp" "$directory/$1"
            }
            """;
        ExecutableScript.Write(Path.Combine(directory, "holder.sh"), $$"""
            {{preamble}}
            stop="$directory/{{StopFile}}"
            wait_gate '{{PrepareGate}}'
            if [ ! -f "$stop" ]; then
                : > "$directory/{{ReadyFile}}"
                wait_gate '{{ReleaseGate}}'
            fi
            if [ ! -f "$stop" ]; then
                trap '' PIPE
                printf '%s\n' '{{ReleaseOutput}}' 2>/dev/null || :
            fi
            # A zombie can keep its PID, but cannot hold the pipes or touch the directory.
            exec >/dev/null 2>&1
            : > "$directory/{{DoneFile}}"

            """);
        ExecutableScript.Write(Path.Combine(directory, "intermediate.sh"), $$"""
            {{preamble}}
            "$directory/holder.sh" &
            holder_pid=$!
            publish_pid '{{HolderPidFile}}' "$holder_pid"
            wait_gate '{{OwnedGate}}'
            if [ -f "$directory/{{StopFile}}" ]; then wait "$holder_pid"; fi

            """);
        ExecutableScript.Write(root, $$"""
            {{preamble}}
            publish_pid '{{RootPidFile}}' "$$"
            "$directory/intermediate.sh" &
            wait "$!"
            : > "$directory/{{ParentExitedFile}}"
            wait_gate '{{LeaveGate}}'

            """);
    }

    // Gates can be opened before the corresponding script reaches its wait. The test owns every
    // endpoint: Windows uses named events, and Unix buffers a single line in a private FIFO.
    private sealed class Gate(string directory, string name) : IDisposable
    {
        private readonly EventWaitHandle? _event = OperatingSystem.IsWindows()
            ? new EventWaitHandle(false, EventResetMode.ManualReset, Path.GetFileName(directory) + "-" + name)
            : null;
        private readonly FileStream? _fifo = !OperatingSystem.IsWindows()
            ? new FileStream(BundleFifo.Create(Path.Combine(directory, name)), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)
            : null;
        private bool _open;

        public void Open()
        {
            if (_open)
            {
                return;
            }

            if (_event is not null)
            {
                _event.Set();
            }
            else
            {
                _fifo!.WriteByte((byte)'\n');
                _fifo.Flush();
            }

            _open = true;
        }

        public void Dispose()
        {
            _event?.Dispose();
            _fifo?.Dispose();
        }
    }
}
