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
            string directory = NewTempDirectory();
            try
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
            }
            finally
            {
                CleanupDirectory(directory);
            }
        }
    }

    [Test]
    public async Task ANonExeTargetIsRefusedOnWindowsAndRunsOnUnix(CancellationToken ct)
    {
        var environment = new ConfigPlatformEnvironment();
        IExternalProcessLauncher launcher = CurrentLauncher(environment, TimeProvider.System);
        string directory = NewTempDirectory();

        try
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
        }
        finally
        {
            CleanupDirectory(directory);
        }
    }

    [Test, Timeout(10_000)]
    public async Task AChildThatNeverExitsIsKilledAtTheDeadline(CancellationToken ct)
    {
        var clock = new TimerObservingFakeTimeProvider();
        IExternalProcessLauncher launcher = CurrentLauncher(new ConfigPlatformEnvironment(), clock);
        string directory = NewTempDirectory();

        try
        {
            // The script starts a grandchild that inherits stdout, then writes the marker: only after
            // that does the test pass the deadline, so the tree exists when it is killed. A parent-only
            // kill leaves the grandchild holding the pipe, so the read never sees EOF.
            string marker = Path.Combine(directory, "ready");
            bool windows = OperatingSystem.IsWindows();
            string script = Path.Combine(directory, windows ? "tree.cmd" : "tree.sh");
            (string fileName, string[] arguments) = windows
                ? (Path.Combine(Environment.SystemDirectory, "cmd.exe"), new[] { "/d", "/c", script })
                : ("/bin/sh", new[] { script });

            ExecutableScript.Write(
                script,
                windows
                    ? $"@echo off\r\nstart /b ping -n 60 127.0.0.1\r\necho ready>\"{marker}\"\r\nping -n 60 127.0.0.1\r\n"
                    : $"#!/bin/sh\nsleep 30 &\necho ready > '{marker}'\nsleep 30\n");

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

            Task<ExternalProcessResult> run = launcher.RunAsync(
                fileName,
                arguments,
                TimeSpan.FromSeconds(3),
                ct);
            await Assert.That(clock.CreatedTimerCount).IsGreaterThan(0);

            await ready.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            clock.Advance(TimeSpan.FromSeconds(3));
            ExternalProcessResult result = await run.WaitAsync(TimeSpan.FromSeconds(5), ct);

            await Assert.That(result.TimedOut).IsTrue();
        }
        finally
        {
            CleanupDirectory(directory);
        }
    }

    [Test, Timeout(20_000)]
    public async Task ABackgroundDescendantHoldingThePipesIsBoundedByTheDeadline(CancellationToken ct)
    {
        var clock = new TimerObservingFakeTimeProvider();
        IExternalProcessLauncher launcher = CurrentLauncher(new ConfigPlatformEnvironment(), clock);
        OrphanTree? tree = null;
        Exception? bodyFailure = null;

        try
        {
            // The root exits before the deadline and leaves an orphaned descendant that inherited
            // stdout/stderr. WaitForExitAsync completes, but the drains block on the descendant. The
            // descendant writes its marker only after its intermediate parent has exited, so the tree
            // walk cannot find it and advancing the clock cannot race with WaitForExitAsync.
            tree = OrphanTree.Create(NewTempDirectory(), rootOutlivesDeadline: false);
            await tree.StartAsync(launcher, TimeSpan.FromSeconds(3), ct);

            clock.Advance(TimeSpan.FromSeconds(3));
            ExternalProcessResult result = await tree.Run.WaitAsync(TimeSpan.FromSeconds(5), ct);

            await Assert.That((result.TimedOut, result.ExitCode)).IsEqualTo((true, 0));
            await Assert.That(tree.DescendantExited).IsFalse();
        }
        catch (Exception exception)
        {
            bodyFailure = exception;
            throw;
        }
        finally
        {
            if (tree is not null)
            {
                await StopAfterBodyAsync(tree, bodyFailure);
            }
        }
    }

    [Test, Timeout(20_000)]
    public async Task ATimedOutCallWaitsForTheKilledTreesPipes(CancellationToken ct)
    {
        var clock = new TimerObservingFakeTimeProvider();
        IExternalProcessLauncher launcher = CurrentLauncher(new ConfigPlatformEnvironment(), clock);
        OrphanTree? tree = null;
        Exception? bodyFailure = null;

        try
        {
            // The root is still running at the deadline, so the call kills it. The descendant that
            // escaped the kill still holds the inherited pipes: the call must keep waiting for them
            // instead of cancelling the drains and returning at the kill.
            tree = OrphanTree.Create(NewTempDirectory(), rootOutlivesDeadline: true);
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
        }
        catch (Exception exception)
        {
            bodyFailure = exception;
            throw;
        }
        finally
        {
            if (tree is not null)
            {
                await StopAfterBodyAsync(tree, bodyFailure);
            }
        }
    }

    [Test, Timeout(20_000)]
    public async Task AnOrphanHoldingThePipesIsAbandonedAfterTheKillGrace(CancellationToken ct)
    {
        var clock = new TimerObservingFakeTimeProvider();
        IExternalProcessLauncher launcher = CurrentLauncher(new ConfigPlatformEnvironment(), clock);
        OrphanTree? tree = null;
        Exception? bodyFailure = null;

        try
        {
            // The orphan never releases the pipes. The call must give up at deadline + KillGrace
            // instead of waiting for a descendant that the parent-PID walk cannot find.
            tree = OrphanTree.Create(NewTempDirectory(), rootOutlivesDeadline: true);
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
        }
        catch (Exception exception)
        {
            bodyFailure = exception;
            throw;
        }
        finally
        {
            if (tree is not null)
            {
                await StopAfterBodyAsync(tree, bodyFailure);
            }
        }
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

        string directory = NewTempDirectory();
        try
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
        }
        finally
        {
            CleanupDirectory(directory);
        }
    }

    [Test]
    public async Task WindowsRefusesUnsafeFileNameCharactersBeforeStartingAnything(CancellationToken ct)
    {
        string directory = NewTempDirectory();
        try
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
                foreach (char character in new[] { '%', '^', '&', '\x7f' })
                {
                    string file = Path.Combine(directory, $"name{character}.exe");
                    File.WriteAllText(file, string.Empty);
                    await AssertRefusedOnWindowsAsync(windowsLauncher, file);
                }

                string separator = Path.DirectorySeparatorChar.ToString();
                foreach (string name in new[]
                {
                    "%COMSPEC%",
                    "fake|pipe.exe",
                    "fake<in.exe",
                    "fake>out.exe",
                    "fake\0.exe",
                    "fake\t.exe",
                    "fake\n.exe",
                })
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
        }
        finally
        {
            CleanupDirectory(directory);
        }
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

        string directory = NewTempDirectory();
        try
        {
            string script = Path.Combine(directory, "code");
            ExecutableScript.Write(script, "#!/bin/sh\necho 1.2.3\n");
            var environment = new ConfigPlatformEnvironment();
            environment.Vars["PATH"] = directory;
            ExternalProcessResult result = await CurrentLauncher(environment, TimeProvider.System)
                .RunAsync("code", ["--version"], TimeSpan.FromSeconds(30), ct);
            await Assert.That(result.StandardOutput.Trim()).IsEqualTo("1.2.3");
        }
        finally
        {
            CleanupDirectory(directory);
        }
    }

    [Test]
    public async Task WindowsRequiresAnExistingRegularExeWithoutStreamsOrTrailingCharacters(CancellationToken ct)
    {
        string directory = NewTempDirectory();
        try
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
        }
        finally
        {
            CleanupDirectory(directory);
        }
    }

    [Test]
    public async Task WindowsNeverExecutesBatchContentRenamedToExe(CancellationToken ct)
    {
        string directory = NewTempDirectory();
        try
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
        }
        finally
        {
            CleanupDirectory(directory);
        }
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

        string directory = NewTempDirectory();
        try
        {
            string script = Path.Combine(directory, "args");
            ExecutableScript.Write(script, "#!/bin/sh\nprintf '%s\\n' \"$1\" \"$2\" \"$3\"\n");
            string[] arguments = ["a b", "$HOME", "&|<>^"];
            ExternalProcessResult result = await CurrentLauncher(new ConfigPlatformEnvironment(), TimeProvider.System)
                .RunAsync(script, arguments, TimeSpan.FromSeconds(30), ct);
            await Assert.That(result.StandardOutput).IsEqualTo("a b\n$HOME\n&|<>^\n");
        }
        finally
        {
            CleanupDirectory(directory);
        }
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
        string directory = NewTempDirectory();

        try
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
        }
        finally
        {
            CleanupDirectory(directory);
        }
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

    private static async Task StopAfterBodyAsync(OrphanTree tree, Exception? bodyFailure)
    {
        try
        {
            await tree.StopAsync();
            CleanupDirectory(tree.Directory);
        }
        catch (Exception) when (bodyFailure is not null)
        {
            // A cleanup failure must never mask the assertion that already failed.
        }
    }

    private static void CleanupDirectory(string directory)
    {
        var deadline = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }

                return;
            }
            catch (IOException exception) when (IsSharingViolation(exception)
                && RemainingMilliseconds(deadline) > 0)
            {
                // A child that was just killed can still hold a handle inside the directory for a
                // moment. Block briefly instead of spinning; the cleanup deadline bounds the retry.
                Thread.Sleep(Math.Min(RemainingMilliseconds(deadline), 10));
            }
        }
    }

    private static int RemainingMilliseconds(Stopwatch deadline) =>
        (int)Math.Max(0, 5000 - deadline.ElapsedMilliseconds);

    private static bool IsSharingViolation(IOException exception) =>
        exception.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021);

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
