using System.ComponentModel;
using System.Diagnostics;
using Ghcp.Platform;
using Ghcp.Platform.Linux;
using Ghcp.Platform.MacOs;
using Ghcp.Platform.Windows;

namespace Ghcp.CodecTests.Platform;

// Any CodecTests class that starts a real child process must join the "exec-script" key.
[NotInParallel("exec-script")]
public sealed class ExternalProcessLauncherTests
{
    [Test]
    public async Task TheOperatingSystemsChildProcessRunsAndItsStdoutIsRead(CancellationToken ct)
    {
        var environment = new ConfigPlatformEnvironment();
        IExternalProcessLauncher launcher = CurrentLauncher(environment, TimeProvider.System);

        if (OperatingSystem.IsWindows())
        {
            string commandProcessor = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            ExternalProcessResult result = await launcher.RunAsync(
                commandProcessor,
                ["/d", "/c", "echo", "1.2.3"],
                TimeSpan.FromSeconds(30),
                ct);

            await Assert.That(result.ExitCode).IsEqualTo(0);
            await Assert.That(result.StandardOutput.Trim()).IsEqualTo("1.2.3");
            await Assert.That(result.TimedOut).IsFalse();
        }
        else
        {
            await InTempDirectoryAsync(async directory =>
            {
                string script = Path.Combine(directory, "code");
                ExecutableScript.Write(script, "#!/bin/sh\necho 1.149.1\n");
                environment.Vars["PATH"] = directory;

                ExternalProcessResult result = await launcher.RunAsync(
                    "code",
                    ["--version"],
                    TimeSpan.FromSeconds(30),
                    ct);

                await Assert.That(result.ExitCode).IsEqualTo(0);
                await Assert.That(result.StandardOutput.Trim()).IsEqualTo("1.149.1");
            });
        }
    }

    [Test]
    public async Task ANonExeTargetIsRefusedOnWindowsAndRunsOnUnix(CancellationToken ct)
    {
        var environment = new ConfigPlatformEnvironment();
        IExternalProcessLauncher launcher = CurrentLauncher(environment, TimeProvider.System);

        await InTempDirectoryAsync(async directory =>
        {
            string batch = Path.Combine(directory, "fake.cmd");

            if (OperatingSystem.IsWindows())
            {
                File.WriteAllText(batch, "@echo off\r\necho 1.2.3\r\n");
                File.WriteAllText(Path.Combine(directory, "fake.bat"), "@echo off\r\necho 1.2.3\r\n");

                // Allowlist: only a name that literally ends in `.exe` may start. Win32 drops trailing
                // dots, spaces, tabs, newlines, quotes and U+00A0 before it opens a name and reads
                // `name::$DATA` as that file, so every spelling below reaches the batch launcher behind
                // a name check that only looks at the extension (CVE-2024-27980).
                string[] refusedPaths =
                [
                    batch,
                    Path.Combine(directory, "FAKE.CMD"),
                    Path.Combine(directory, "fake.bat"),
                    Path.Combine(directory, "fake.bat "),
                    Path.Combine(directory, "fake.cmd."),
                    Path.Combine(directory, "fake.bat."),
                    Path.Combine(directory, "fake.cmd\t"),
                    Path.Combine(directory, "fake.cmd\n"),
                    Path.Combine(directory, "fake.cmd\r"),
                    Path.Combine(directory, "fake.cmd\v"),
                    Path.Combine(directory, "fake.cmd\u00A0"),
                    Path.Combine(directory, "fake.cmd\""),
                    Path.Combine(directory, "fake.cmd .\t"),
                    Path.Combine(directory, "fake.cmd::$DATA"),
                    Path.Combine(directory, "fake.exe::$DATA"),
                    Path.Combine(directory, "fake.com"),
                    Path.Combine(directory, "fake"),
                ];

                foreach (string refusedPath in refusedPaths)
                {
                    Exception? observed = null;
                    try
                    {
                        await launcher.RunAsync(refusedPath, [], TimeSpan.FromSeconds(30), ct);
                    }
                    catch (Exception ex)
                    {
                        observed = ex;
                    }

                    await Assert.That(observed is ArgumentException)
                        .IsTrue()
                        .Because($"'{refusedPath}' must be refused, observed {observed?.GetType().Name ?? "a started process"}");
                }

                // The allowlist is ordinal-ignore-case: the same cmd.exe under an upper-case spelling runs.
                ExternalProcessResult allowed = await launcher.RunAsync(
                    Path.Combine(Environment.SystemDirectory, "CMD.EXE"),
                    ["/d", "/c", "echo", "1.2.3"],
                    TimeSpan.FromSeconds(30),
                    ct);
                await Assert.That(allowed.ExitCode).IsEqualTo(0);
                await Assert.That(allowed.StandardOutput.Trim()).IsEqualTo("1.2.3");
            }
            else
            {
                ExecutableScript.Write(batch, "#!/bin/sh\necho 5.5.5\n");

                ExternalProcessResult result = await launcher.RunAsync(
                    batch,
                    [],
                    TimeSpan.FromSeconds(30),
                    ct);

                await Assert.That(result.StandardOutput.Trim()).IsEqualTo("5.5.5");
            }
        });
    }

    [Test, Timeout(10_000)]
    public async Task AChildThatNeverExitsIsKilledAtTheDeadline(CancellationToken ct)
    {
        var clock = new TimerObservingFakeTimeProvider();
        IExternalProcessLauncher launcher = CurrentLauncher(new ConfigPlatformEnvironment(), clock);
        string directory = NewTempDirectory();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task<ExternalProcessResult>? run = null;
        Exception? bodyFailure = null;

        try
        {
            // The script starts a grandchild that inherits stdout, then writes the marker: only after
            // that does the test pass the deadline, so the tree exists when it is killed. A parent-only
            // kill leaves the grandchild holding the pipe, so the read never sees EOF.
            string marker = Path.Combine(directory, "ready");
            bool windows = OperatingSystem.IsWindows();
            string script = Path.Combine(directory, windows ? "tree.ps1" : "tree.sh");
            (string fileName, string[] arguments) = windows
                ? (Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                    new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script })
                : ("/bin/sh", new[] { script });

            ExecutableScript.Write(
                script,
                windows
                    ? """
                        $ErrorActionPreference = 'Stop'
                        $start = New-Object System.Diagnostics.ProcessStartInfo
                        $start.FileName = Join-Path ([Environment]::SystemDirectory) 'ping.exe'
                        $start.Arguments = '-n 30 127.0.0.1'
                        $start.UseShellExecute = $false
                        $start.RedirectStandardInput = $true
                        $child = [System.Diagnostics.Process]::Start($start)
                        $child.StandardInput.Close()
                        [IO.File]::WriteAllText((Join-Path $PSScriptRoot 'ready'), '')
                        $child.WaitForExit()
                        """
                    : """
                        #!/bin/sh
                        sleep 30 &
                        echo ready > "${0%/*}/ready"
                        wait
                        """);

            using var watcher = new FileSystemWatcher(directory);
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            watcher.Created += (_, args) =>
            {
                if (string.Equals(args.Name, Path.GetFileName(marker), StringComparison.Ordinal))
                {
                    ready.TrySetResult();
                }
            };
            watcher.EnableRaisingEvents = true;

            run = launcher.RunAsync(
                fileName,
                arguments,
                TimeSpan.FromSeconds(3),
                stop.Token);
            await Assert.That(clock.CreatedTimerCount).IsGreaterThan(0);

            await ready.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            clock.Advance(TimeSpan.FromSeconds(3));
            ExternalProcessResult result = await run.WaitAsync(TimeSpan.FromSeconds(5), ct);

            await Assert.That(result.TimedOut).IsTrue();
        }
        catch (Exception exception)
        {
            bodyFailure = exception;
            throw;
        }
        finally
        {
            await CleanupAsync(directory, bodyFailure, async () =>
            {
                if (run is null || run.IsCompleted)
                {
                    return;
                }

                stop.Cancel();
                using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                Task grace = clock.WaitForTimerAsync(ChildProcessRunner.KillGrace);
                if (await Task.WhenAny(run, grace).WaitAsync(bound.Token) == grace)
                {
                    clock.Advance(ChildProcessRunner.KillGrace);
                }

                try
                {
                    await run.WaitAsync(bound.Token);
                }
                catch (OperationCanceledException) when (run.IsCanceled)
                {
                    // This observes cancellation of the launcher, not of the cleanup wait.
                }
            });
        }
    }

    [Test, Timeout(20_000)]
    public async Task ABackgroundDescendantHoldingThePipesIsBoundedByTheDeadline(CancellationToken ct)
    {
        var clock = new TimerObservingFakeTimeProvider();
        IExternalProcessLauncher launcher = CurrentLauncher(new ConfigPlatformEnvironment(), clock);

        await InOrphanTreeAsync(rootOutlivesDeadline: false, clock, async tree =>
        {
            // Readiness proves the root exited, not that the launcher's async exit notification ran.
            // The remaining orphan holds the pipes; only the initial deadline should be needed.
            await tree.StartAsync(launcher, TimeSpan.FromSeconds(3), ct);

            long sequence = clock.TimerSequence;
            clock.Advance(TimeSpan.FromSeconds(3));
            ExternalProcessResult result = await tree.Run.WaitAsync(TimeSpan.FromSeconds(5), ct);

            await Assert.That((result.TimedOut, result.ExitCode)).IsEqualTo((true, 0));
            await Assert.That(clock.TimerSequence).IsEqualTo(sequence);
            await Assert.That(tree.DescendantExited).IsFalse();
        });
    }

    [Test, Timeout(20_000)]
    public async Task ATimedOutCallWaitsForTheKilledTreesPipes(CancellationToken ct)
    {
        var clock = new TimerObservingFakeTimeProvider();
        IExternalProcessLauncher launcher = CurrentLauncher(new ConfigPlatformEnvironment(), clock);

        await InOrphanTreeAsync(rootOutlivesDeadline: true, clock, async tree =>
        {
            // The root is still running at the deadline, so the call kills it. The descendant that
            // escaped the kill still holds the inherited pipes: the call must keep waiting for them
            // instead of cancelling the drains and returning at the kill.
            await tree.StartAsync(launcher, TimeSpan.FromSeconds(3), ct);

            long sequence = clock.TimerSequence;
            clock.Advance(TimeSpan.FromSeconds(3));

            Task grace = clock.WaitForTimerAsync(ChildProcessRunner.KillGrace, sequence);
            Task first = await Task.WhenAny(grace, tree.Run).WaitAsync(TimeSpan.FromSeconds(10), ct);
            await Assert.That(ReferenceEquals(first, grace)).IsTrue()
                .Because("the timed-out call must wait for the killed tree's pipes, not cancel them at the kill");
            await Assert.That(tree.Run.IsCompleted).IsFalse();

            await tree.ReleaseAsync(ct);
            ExternalProcessResult result = await tree.Run.WaitAsync(TimeSpan.FromSeconds(5), ct);

            await Assert.That(result.TimedOut).IsTrue();
        });
    }

    [Test, Timeout(20_000)]
    public async Task AnOrphanHoldingThePipesIsAbandonedAfterTheKillGrace(CancellationToken ct)
    {
        var clock = new TimerObservingFakeTimeProvider();
        IExternalProcessLauncher launcher = CurrentLauncher(new ConfigPlatformEnvironment(), clock);

        await InOrphanTreeAsync(rootOutlivesDeadline: true, clock, async tree =>
        {
            // The orphan never releases the pipes. After killing the root, the call must give up
            // when KillGrace expires rather than waiting for the unreachable descendant.
            await tree.StartAsync(launcher, TimeSpan.FromSeconds(3), ct);

            long sequence = clock.TimerSequence;
            clock.Advance(TimeSpan.FromSeconds(3));

            Task grace = clock.WaitForTimerAsync(ChildProcessRunner.KillGrace, sequence);
            Task first = await Task.WhenAny(grace, tree.Run).WaitAsync(TimeSpan.FromSeconds(10), ct);
            await Assert.That(ReferenceEquals(first, grace)).IsTrue();

            clock.Advance(ChildProcessRunner.KillGrace);
            ExternalProcessResult result = await tree.Run.WaitAsync(TimeSpan.FromSeconds(5), ct);

            await Assert.That(result.TimedOut).IsTrue();
            await Assert.That(tree.DescendantExited).IsFalse();
        });
    }

    [Test, Timeout(20_000)]
    public async Task CancellingReadinessStillStopsTheOrphanTree(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var clock = new TimerObservingFakeTimeProvider();
        IExternalProcessLauncher launcher = CurrentLauncher(new ConfigPlatformEnvironment(), clock);
        Task<ExternalProcessResult>? run = null;
        string? directory = null;

        await InOrphanTreeAsync(rootOutlivesDeadline: true, clock, async tree =>
        {
            await Assert.That(async () => await tree.StartAsync(launcher, TimeSpan.FromSeconds(3), new CancellationToken(true)))
                .Throws<OperationCanceledException>();
            run = tree.Run;
            directory = tree.Directory;
        });

        await Assert.That(run is { IsCanceled: true }).IsTrue();
        await Assert.That(Directory.Exists(directory)).IsFalse();
    }

    [Test]
    public async Task WindowsScriptDirectoryCleanupWaitsForAFileHandleToClose()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        await InTempDirectoryAsync(async directory =>
        {
            string scripts = Directory.CreateDirectory(Path.Combine(directory, "scripts")).FullName;
            Task delete;
            using (File.Create(Path.Combine(scripts, "in-use.cmd")))
            {
                // The first attempt happens before DeleteDirectoryAsync yields to wait for the OS.
                delete = DeleteDirectoryAsync(scripts);
            }

            await delete;
            await Assert.That(Directory.Exists(scripts)).IsFalse();
        });
    }

    [Test]
    public async Task ARealChildExitCodeIsReported(CancellationToken ct)
    {
        IExternalProcessLauncher launcher = CurrentLauncher(new ConfigPlatformEnvironment(), TimeProvider.System);

        ExternalProcessResult result = OperatingSystem.IsWindows()
            ? await launcher.RunAsync(
                Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                ["/d", "/c", "exit", "3"],
                TimeSpan.FromSeconds(30),
                ct)
            : await launcher.RunAsync("/bin/sh", ["-c", "exit 3"], TimeSpan.FromSeconds(30), ct);

        await Assert.That(result.ExitCode).IsEqualTo(3);
        await Assert.That(result.TimedOut).IsFalse();
    }

    [Test]
    public async Task BareNamesAreResolvedOnlyOnUnixAndWindowsRequireAFullyQualifiedPath(CancellationToken ct)
    {
        var environment = new ConfigPlatformEnvironment();
        IExternalProcessLauncher launcher = CurrentLauncher(environment, TimeProvider.System);

        if (OperatingSystem.IsWindows())
        {
            // Windows never searches PATH: a bare name is refused even when it is on PATH.
            environment.Vars["PATH"] = Environment.SystemDirectory;
            await AssertRefusedOnWindowsAsync(launcher, "cmd.exe");
            return;
        }

        await InTempDirectoryAsync(async directory =>
        {
            string notExecutable = Path.Combine(directory, "first");
            string executable = Path.Combine(directory, "second");
            Directory.CreateDirectory(notExecutable);
            Directory.CreateDirectory(executable);

            File.WriteAllText(Path.Combine(notExecutable, "code"), "#!/bin/sh\necho 1.0.0\n");
            string script = Path.Combine(executable, "code");
            ExecutableScript.Write(script, "#!/bin/sh\necho 9.8.7\n");

            // execvp skips a PATH hit it may not execute instead of failing the lookup.
            environment.Vars["PATH"] = notExecutable + Path.PathSeparator + executable;
            ExternalProcessResult result = await launcher.RunAsync(
                "code",
                ["--version"],
                TimeSpan.FromSeconds(30),
                ct);

            await Assert.That(result.StandardOutput.Trim()).IsEqualTo("9.8.7");

            environment.Vars["PATH"] = notExecutable;
            await Assert.That(async () => await launcher.RunAsync(
                    "code",
                    ["--version"],
                    TimeSpan.FromSeconds(30),
                    ct))
                .Throws<FileNotFoundException>();
        });
    }

    [Test]
    public async Task WindowsRefusesUnsafeFileNameCharactersBeforeStartingAnything(CancellationToken ct)
    {
        await InTempDirectoryAsync(async directory =>
        {
            if (OperatingSystem.IsWindows())
            {
                string batch = Path.Combine(directory, "fake.cmd");
                string marker = Path.Combine(directory, "ran");
                File.WriteAllText(batch, $"@echo off\r\necho ran > \"{marker}\"\r\n");

                var windowsLauncher = new WindowsExternalProcessLauncher(TimeProvider.System);
                await AssertRefusedOnWindowsAsync(windowsLauncher, Path.Combine(directory, "fake.cmd\" x.exe"));
                await AssertRefusedOnWindowsAsync(windowsLauncher, Path.Combine(directory, "fake.cmd\" \"x.exe"));
                await Assert.That(File.Exists(marker)).IsFalse();

                // These characters are legal in NTFS names. The files exist, so without rule (a)
                // rules (b) and (c) would accept them and Process.Start would fail only on the PE load.
                foreach (char character in "%^&\x7f")
                {
                    string file = Path.Combine(directory, $"name{character}.exe");
                    File.WriteAllText(file, string.Empty);
                    await AssertRefusedOnWindowsAsync(windowsLauncher, file);
                }

                string separator = Path.DirectorySeparatorChar.ToString();
                string[] names =
                [
                    "%COMSPEC%",
                    "fake|pipe.exe",
                    "fake<in.exe",
                    "fake>out.exe",
                    "fake\0.exe",
                    "fake\t.exe",
                    "fake\n.exe",
                ];
                foreach (string name in names)
                {
                    await AssertRefusedOnWindowsAsync(
                        windowsLauncher,
                        directory + Path.DirectorySeparatorChar + name);
                }

                await AssertRefusedOnWindowsAsync(windowsLauncher, separator + "fake.exe");
                return;
            }

            // Unix has no Windows character policy: a 0755 script whose name has shell
            // metacharacters runs directly and its arguments are not shell-expanded.
            string script = Path.Combine(directory, "code&echo");
            ExecutableScript.Write(script, "#!/bin/sh\nprintf '%s\\n' \"$1\" \"$2\"\n");
            IExternalProcessLauncher unixLauncher = CurrentLauncher(new ConfigPlatformEnvironment(), TimeProvider.System);
            ExternalProcessResult result = await unixLauncher.RunAsync(
                script,
                ["a b", "&|<>^%"],
                TimeSpan.FromSeconds(30),
                ct);
            await Assert.That((result.ExitCode, result.StandardOutput)).IsEqualTo((0, "a b\n&|<>^%\n"));
        });
    }

    [Test]
    public async Task WindowsRequiresAFullyQualifiedDrivePathAndNeverSearchesPath(CancellationToken ct)
    {
        if (OperatingSystem.IsWindows())
        {
            string host = Environment.ProcessPath!;
            var launcher = new WindowsExternalProcessLauncher(TimeProvider.System);
            string[] refused =
            [
                "cmd.exe",
                Path.GetFileName(host),
                Path.GetRelativePath(Environment.CurrentDirectory, host),
                host.Remove(2, 1),
                host[2..],
                @"\\?\" + host,
                @"\\.\" + host,
                @"\\localhost\" + host[0] + "$" + host[2..],
                @"\\server\share\x.exe",
            ];

            foreach (string fileName in refused)
            {
                await AssertRefusedOnWindowsAsync(launcher, fileName);
            }

            return;
        }

        await InTempDirectoryAsync(async directory =>
        {
            string script = Path.Combine(directory, "code");
            ExecutableScript.Write(script, "#!/bin/sh\necho 1.2.3\n");
            var environment = new ConfigPlatformEnvironment();
            environment.Vars["PATH"] = directory;
            ExternalProcessResult result = await CurrentLauncher(environment, TimeProvider.System)
                .RunAsync("code", ["--version"], TimeSpan.FromSeconds(30), ct);
            await Assert.That(result.StandardOutput.Trim()).IsEqualTo("1.2.3");
        });
    }

    [Test]
    public async Task WindowsRequiresAnExistingRegularExeWithoutStreamsOrTrailingCharacters(CancellationToken ct)
    {
        await InTempDirectoryAsync(async directory =>
        {
            if (OperatingSystem.IsWindows())
            {
                string folder = Directory.CreateDirectory(Path.Combine(directory, "folder.exe")).FullName;
                string regular = Path.Combine(directory, "regular.exe");
                string batch = Path.Combine(directory, "regular.cmd");
                string streamed = Path.Combine(directory, "stream.cmd");
                File.WriteAllText(regular, string.Empty);
                File.WriteAllText(batch, "@echo off\r\necho 1.2.3\r\n");
                File.WriteAllText(streamed, "@echo off\r\necho 1.2.3\r\n");

                var launcher = new WindowsExternalProcessLauncher(TimeProvider.System);
                foreach (string fileName in new[]
                {
                    folder,
                    Path.Combine(directory, "missing.exe"),
                    batch,
                    regular + ".",
                    regular + " ",
                    streamed + ":s.exe",
                    regular + ":s.exe",
                    regular + "::$DATA",
                })
                {
                    await AssertRefusedOnWindowsAsync(launcher, fileName);
                }

                ProcessStartInfo accepted = WindowsExternalProcessLauncher.BuildRunStartInfo(
                    Path.Combine(directory, "REGULAR.EXE"),
                    []);
                await Assert.That(accepted.FileName).IsEqualTo(Path.Combine(directory, "REGULAR.EXE"));
                return;
            }

            // Unix does not require an .exe extension: any executable script by absolute path runs.
            string script = Path.Combine(directory, "code");
            ExecutableScript.Write(script, "#!/bin/sh\necho 5.5.5\n");
            ExternalProcessResult result = await CurrentLauncher(new ConfigPlatformEnvironment(), TimeProvider.System)
                .RunAsync(script, [], TimeSpan.FromSeconds(30), ct);
            await Assert.That(result.StandardOutput.Trim()).IsEqualTo("5.5.5");
        });
    }

    [Test]
    public async Task WindowsNeverExecutesBatchContentRenamedToExe(CancellationToken ct)
    {
        await InTempDirectoryAsync(async directory =>
        {
            string file = Path.Combine(directory, "x.exe");
            string marker = Path.Combine(directory, "ran");
            ExecutableScript.Write(
                file,
                OperatingSystem.IsWindows()
                    ? $"@echo off\r\necho ran > \"{marker}\"\r\n"
                    : "#!/bin/sh\necho 9.9.9\n");

            if (OperatingSystem.IsWindows())
            {
                var launcher = new WindowsExternalProcessLauncher(TimeProvider.System);
                int? nativeError = null;
                try
                {
                    await launcher.RunAsync(file, ["--help"], TimeSpan.FromSeconds(30), ct);
                }
                catch (Win32Exception exception)
                {
                    nativeError = exception.NativeErrorCode;
                }

                const int BadExeFormat = 193;
                const int ExeMachineTypeMismatch = 216;
                await Assert.That((nativeError is BadExeFormat or ExeMachineTypeMismatch, File.Exists(marker)))
                    .IsEqualTo((true, false));
                return;
            }

            // Unix has no extension policy: a script named x.exe runs through its shebang.
            ExternalProcessResult result = await CurrentLauncher(new ConfigPlatformEnvironment(), TimeProvider.System)
                .RunAsync(file, [], TimeSpan.FromSeconds(30), ct);
            await Assert.That(result.StandardOutput.Trim()).IsEqualTo("9.9.9");
        });
    }

    [Test]
    public async Task TheLauncherPassesArgumentsOnlyThroughArgumentListWithoutAShell(CancellationToken ct)
    {
        if (OperatingSystem.IsWindows())
        {
            string host = Environment.ProcessPath!;
            string[] arguments = ["a b", "", "\"quoted\"", @"C:\ends with backslash\", "%COMSPEC%", "&|<>^"];
            ProcessStartInfo info = WindowsExternalProcessLauncher.BuildRunStartInfo(host, arguments);
            await Assert.That((info.FileName, info.Arguments, info.UseShellExecute, info.CreateNoWindow))
                .IsEqualTo((host, string.Empty, false, true));
            await Assert.That(info.ArgumentList.SequenceEqual(arguments)).IsTrue();
            await Assert.That((info.RedirectStandardInput, info.RedirectStandardOutput, info.RedirectStandardError))
                .IsEqualTo((true, true, true));
            return;
        }

        await InTempDirectoryAsync(async directory =>
        {
            string script = Path.Combine(directory, "args");
            ExecutableScript.Write(script, "#!/bin/sh\nprintf '%s\\n' \"$1\" \"$2\" \"$3\"\n");
            string[] arguments = ["a b", "$HOME", "&|<>^"];
            ExternalProcessResult result = await CurrentLauncher(new ConfigPlatformEnvironment(), TimeProvider.System)
                .RunAsync(script, arguments, TimeSpan.FromSeconds(30), ct);
            await Assert.That(result.StandardOutput).IsEqualTo("a b\n$HOME\n&|<>^\n");
        });
    }

    [Test]
    public async Task AQualifiedExistingExeTargetRunsWithCapturedStdout(CancellationToken ct)
    {
        string host = Environment.ProcessPath!;
        IExternalProcessLauncher launcher = CurrentLauncher(new ConfigPlatformEnvironment(), TimeProvider.System);
        ExternalProcessResult result = await launcher.RunAsync(host, ["--help"], TimeSpan.FromSeconds(30), ct);
        await Assert.That((result.ExitCode, result.TimedOut, result.StandardOutput.Length > 0))
            .IsEqualTo((0, false, true));
    }

    [Test]
    public async Task StdoutOverSixtyFourKiBIsCapped(CancellationToken ct)
    {
        IExternalProcessLauncher launcher = CurrentLauncher(new ConfigPlatformEnvironment(), TimeProvider.System);

        await InTempDirectoryAsync(async directory =>
        {
            string big = Path.Combine(directory, "big.txt");
            File.WriteAllText(big, new string('x', 100 * 1024));

            ExternalProcessResult result = OperatingSystem.IsWindows()
                ? await launcher.RunAsync(
                    Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                    ["/d", "/c", "type", big],
                    TimeSpan.FromSeconds(30),
                    ct)
                : await launcher.RunAsync("/bin/cat", [big], TimeSpan.FromSeconds(30), ct);

            await Assert.That(result.StandardOutput.Length).IsEqualTo(ChildProcessRunner.MaximumStdoutBytes);
        });
    }

    private static IExternalProcessLauncher CurrentLauncher(IPlatformEnvironment environment, TimeProvider timeProvider)
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsExternalProcessLauncher(timeProvider);
        }

        return OperatingSystem.IsMacOS()
            ? new MacOsExternalProcessLauncher(environment, timeProvider)
            : new LinuxExternalProcessLauncher(environment, timeProvider);
    }

    private static string NewTempDirectory()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ghcp-launcher-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static async Task InOrphanTreeAsync(bool rootOutlivesDeadline, TimerObservingFakeTimeProvider clock, Func<OrphanTree, Task> body)
    {
        string directory = NewTempDirectory();
        OrphanTree? tree = null;
        Exception? bodyFailure = null;
        try
        {
            tree = OrphanTree.Create(directory, rootOutlivesDeadline, clock);
            await body(tree);
        }
        catch (Exception exception)
        {
            bodyFailure = exception;
            throw;
        }
        finally
        {
            await CleanupAsync(directory, bodyFailure, tree is null ? null : tree.StopAsync);
        }
    }

    private static async Task InTempDirectoryAsync(Func<string, Task> body)
    {
        string directory = NewTempDirectory();
        Exception? bodyFailure = null;
        try
        {
            await body(directory);
        }
        catch (Exception exception)
        {
            bodyFailure = exception;
            throw;
        }
        finally
        {
            await CleanupAsync(directory, bodyFailure);
        }
    }

    private static async Task CleanupAsync(string directory, Exception? bodyFailure, Func<Task>? stop = null)
    {
        Exception? stopFailure = null;
        try
        {
            if (stop is not null)
            {
                await stop();
            }
        }
        catch (Exception exception)
        {
            stopFailure = exception;
            if (bodyFailure is null)
            {
                throw;
            }

            bodyFailure.Data["ProcessCleanupFailure"] = exception;
        }
        finally
        {
            try
            {
                await DeleteDirectoryAsync(directory);
            }
            catch (Exception exception) when ((bodyFailure ?? stopFailure) is not null)
            {
                // A deletion failure must never mask an earlier test or process cleanup failure.
                (bodyFailure ?? stopFailure)!.Data["DirectoryCleanupFailure"] = exception;
            }
        }
    }

    private static async Task DeleteDirectoryAsync(string directory)
    {
        const int sharingViolation = unchecked((int)0x80070020);
        const int lockViolation = unchecked((int)0x80070021);
        using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        while (true)
        {
            try
            {
                Directory.Delete(directory, recursive: true);
                return;
            }
            catch (IOException exception) when (OperatingSystem.IsWindows()
                && exception.HResult is sharingViolation or lockViolation && !bound.IsCancellationRequested)
            {
                // Pipe EOF can precede the OS releasing the last script file handle.
                await Task.Delay(TimeSpan.FromMilliseconds(25));
            }
        }
    }

    private static async Task AssertRefusedOnWindowsAsync(IExternalProcessLauncher launcher, string fileName)
    {
        Exception? observed = null;
        try
        {
            await launcher.RunAsync(fileName, ["--help"], TimeSpan.FromSeconds(30), CancellationToken.None);
        }
        catch (Exception exception)
        {
            observed = exception;
        }

        await Assert.That(observed is ArgumentException)
            .IsTrue()
            .Because($"'{fileName}' must be refused, observed {observed?.GetType().Name ?? "a started process"}");
    }
}
