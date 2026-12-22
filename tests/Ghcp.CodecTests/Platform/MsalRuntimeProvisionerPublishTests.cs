using System.Reflection;
using System.Runtime.Versioning;
using Ghcp.Platform;
using Ghcp.Platform.Windows;
using TUnit.Core.Enums;

namespace Ghcp.CodecTests.Platform;

[SupportedOSPlatform("windows")]
public sealed class MsalRuntimeProvisionerPublishTests
{
    private static readonly FieldInfo ProcessPath = typeof(MsalRuntimeLoader).GetField(
        "processVerifiedPath", BindingFlags.Static | BindingFlags.NonPublic)!;

    [Test, RunOn(OS.Windows), NotInParallel, Timeout(10_000)]
    public async Task AcceptedLoadPublishesProcessVerifiedPath(CancellationToken ct)
    {
        await WithProcessPath(null, async appDirectory =>
        {
            string finalPath = MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
            using MsalRuntimeProvisioner provisioner = NewProvisioner(appDirectory, (_, _, _, _) =>
                new AuthenticodeVerifier.Outcome(true, false, null));

            M365BrokerResult<MsalRuntimeModule> result = await provisioner.AcquireModuleAsync(ct);

            await Assert.That(result.Failure).IsNull();
            await Assert.That((string?)ProcessPath.GetValue(null)).IsEqualTo(finalPath);
        });
    }

    [Test, RunOn(OS.Windows), NotInParallel, Timeout(10_000)]
    public async Task DiscardedLoadAfterDisposeLeavesProcessVerifiedPathUntouched(CancellationToken ct)
    {
        const string sentinel = @"C:\sentinel\msalruntime.dll";
        await WithProcessPath(sentinel, async appDirectory =>
        {
            _ = MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            int verifications = 0;
            using MsalRuntimeProvisioner provisioner = NewProvisioner(appDirectory, (_, _, _, _) =>
            {
                if (Interlocked.Increment(ref verifications) == 1)
                {
                    entered.Set();
                    release.Wait(ct);
                }

                return new AuthenticodeVerifier.Outcome(true, false, null);
            });

            Task<M365BrokerResult<MsalRuntimeModule>> pending =
                Task.Run(async () => await provisioner.AcquireModuleAsync(ct), ct);
            await Task.Run(() => entered.Wait(ct), ct);
            provisioner.Dispose();
            release.Set();

            M365BrokerResult<MsalRuntimeModule> result = await pending.WaitAsync(ct);
            await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
            await Assert.That((string?)ProcessPath.GetValue(null)).IsEqualTo(sentinel);
        });
    }

    private static MsalRuntimeProvisioner NewProvisioner(
        string appDirectory,
        Func<string, nint, AuthenticodeVerifier.RevocationMode, bool, AuthenticodeVerifier.Outcome> verifier) =>
        new(
            appDirectory,
            () => throw new InvalidOperationException("no client expected"),
            TimeProvider.System,
            new LoaderTestAbi { FakeLoadLibrary = true },
            pin: MsalRuntimePins.X64,
            revocation: AuthenticodeVerifier.RevocationMode.None,
            verifier: verifier);

    private static async Task WithProcessPath(string? value, Func<string, Task> body)
    {
        string? previous = (string?)ProcessPath.GetValue(null);
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        ProcessPath.SetValue(null, value);
        try
        {
            await body(appDirectory);
        }
        finally
        {
            ProcessPath.SetValue(null, previous);
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }
    }
}
