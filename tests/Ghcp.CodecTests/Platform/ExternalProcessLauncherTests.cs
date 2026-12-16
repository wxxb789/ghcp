using Ghcp.Platform;
using Ghcp.Platform.Linux;
using Ghcp.Platform.MacOs;
using Ghcp.Platform.Windows;

namespace Ghcp.CodecTests.Platform;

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
                File.WriteAllText(script, "#!/bin/sh\necho 1.149.1\n");
                File.SetUnixFileMode(
                    script,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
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
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Test]
    public async Task ABatchFileNameIsRefusedOnWindowsAndRunsOnUnix(CancellationToken ct)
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

                await Assert.That(async () => await launcher.RunAsync(
                        batch,
                        [],
                        TimeSpan.FromSeconds(30),
                        ct))
                    .Throws<ArgumentException>();
            }
            else
            {
                File.WriteAllText(batch, "#!/bin/sh\necho 5.5.5\n");
                File.SetUnixFileMode(
                    batch,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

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
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test, Timeout(10_000)]
    public async Task AChildThatNeverExitsIsKilledAtTheDeadline(CancellationToken ct)
    {
        var clock = new TimerObservingFakeTimeProvider();
        IExternalProcessLauncher launcher = CurrentLauncher(new ConfigPlatformEnvironment(), clock);

        (string fileName, string[] arguments) = OperatingSystem.IsWindows()
            ? (Path.Combine(Environment.SystemDirectory, "cmd.exe"), new[] { "/d", "/c", "ping", "-n", "60", "127.0.0.1" })
            : ("/bin/sh", new[] { "-c", "sleep 30" });

        Task<ExternalProcessResult> run = launcher.RunAsync(
            fileName,
            arguments,
            TimeSpan.FromSeconds(3),
            ct);
        await Assert.That(clock.CreatedTimerCount).IsGreaterThan(0);

        clock.Advance(TimeSpan.FromSeconds(3));
        ExternalProcessResult result = await run;

        await Assert.That(result.TimedOut).IsTrue();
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
            Directory.Delete(directory, recursive: true);
        }
    }

    private static IExternalProcessLauncher CurrentLauncher(IPlatformEnvironment environment, TimeProvider timeProvider)
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsExternalProcessLauncher(environment, timeProvider);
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
}
