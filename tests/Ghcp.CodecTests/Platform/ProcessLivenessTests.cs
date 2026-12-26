using System.Diagnostics;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.CodecTests.Platform;

public sealed class ProcessLivenessTests
{
    [Test, Timeout(10_000)]
    public async Task CurrentProcessIsRunning(CancellationToken ct)
    {
        IProcessLiveness liveness = CreateLiveness();

        ProcessLivenessResult result = liveness.Probe(Environment.ProcessId);

        await Assert.That(result.State).IsEqualTo(ProcessLivenessState.Running);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task LiveChildIsRunning(CancellationToken ct)
    {
        IProcessLiveness liveness = CreateLiveness();
        using Process child = StartBlockingChild();
        try
        {
            ProcessLivenessResult result = liveness.Probe(child.Id);

            await Assert.That(result.State).IsEqualTo(ProcessLivenessState.Running);
        }
        finally
        {
            try
            {
                child.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            await child.WaitForExitAsync(ct);
        }
    }

    [Test, Timeout(10_000)]
    public async Task WaitedExitedChildIsExited(CancellationToken ct)
    {
        IProcessLiveness liveness = CreateLiveness();
        using Process child = StartQuickExitChild();
        int exitedPid = child.Id;
        await child.WaitForExitAsync(ct);

        ProcessLivenessResult result = liveness.Probe(exitedPid);

        await Assert.That(result.State).IsEqualTo(ProcessLivenessState.Exited);
    }

    private static IProcessLiveness CreateLiveness()
    {
        var services = new ServiceCollection();
        PlatformRegistration.AddGhcpPlatform(
            services,
            new FakePlatformEnvironment(home: Path.GetTempPath()),
            TimeProvider.System);
        using ServiceProvider provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IProcessLiveness>();
    }

    private static Process StartBlockingChild()
    {
        var info = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe", "/c \"set /p x=\"")
            : new ProcessStartInfo("/bin/sh", "-c \"read x\"");
        info.UseShellExecute = false;
        info.RedirectStandardInput = true;
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        return Process.Start(info)!;
    }

    private static Process StartQuickExitChild()
    {
        var info = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe", "/c exit 0")
            : new ProcessStartInfo("/bin/sh", "-c \"exit 0\"");
        info.UseShellExecute = false;
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        return Process.Start(info)!;
    }
}
