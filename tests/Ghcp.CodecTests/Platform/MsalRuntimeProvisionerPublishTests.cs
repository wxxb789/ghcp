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

            // The discarded load's directory handles are closed, not parked on the loader: the held
            // native tree can be deleted while the provisioner object is still alive.
            string native = Path.Combine(appDirectory, "native");
            Directory.Delete(native, recursive: true);
            await Assert.That(Directory.Exists(native)).IsFalse();
        });
    }

    private static MsalRuntimeProvisioner NewProvisioner(
        string appDirectory,
        Func<string, nint, AuthenticodeVerifier.RevocationMode, bool, AuthenticodeVerifier.Outcome> verifier,
        LoaderTestAbi? abi = null) =>
        new(
            appDirectory,
            () => throw new InvalidOperationException("no client expected"),
            TimeProvider.System,
            abi ?? new LoaderTestAbi { FakeLoadLibrary = true },
            pin: MsalRuntimePins.X64,
            revocation: AuthenticodeVerifier.RevocationMode.None,
            verifier: verifier);

    [Test, RunOn(OS.Windows), NotInParallel, Timeout(10_000)]
    public async Task ConcurrentColdProbesKeepOneModuleAndDiscardTheDuplicate(CancellationToken ct)
    {
        await WithProcessPath(null, async appDirectory =>
        {
            _ = MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            int verifications = 0;
            var abi = new LoaderTestAbi { FakeLoadLibrary = true };
            using MsalRuntimeProvisioner provisioner = NewProvisioner(appDirectory, (_, _, _, _) =>
            {
                if (Interlocked.Increment(ref verifications) == 1)
                {
                    entered.Set();
                    release.Wait(ct);
                }

                return new AuthenticodeVerifier.Outcome(true, false, null);
            }, abi);

            Task<M365BrokerResult<MsalRuntimeModule>> first =
                Task.Run(async () => await provisioner.AcquireModuleAsync(ct), ct);
            await Task.Run(() => entered.Wait(ct), ct);
            Task<M365BrokerResult<MsalRuntimeModule>> second =
                Task.Run(async () => await provisioner.AcquireModuleAsync(ct), ct);
            release.Set();
            M365BrokerResult<MsalRuntimeModule>[] results = await Task.WhenAll(first, second).WaitAsync(ct);

            await Assert.That(results.All(result => result.Failure is null)).IsTrue();
            await Assert.That(ReferenceEquals(results[0].Value, results[1].Value)).IsTrue();
            // Both probes walked the four held native directories; only the published module keeps them,
            // because the duplicate is discarded together with its handles.
            await Assert.That(abi.LiveDirectoryHandles).IsEqualTo(4);
            await Assert.That(results[0].Value!.Handles!.Count).IsEqualTo(0);
        });
    }

    [Test, RunOn(OS.Windows), NotInParallel, Timeout(10_000)]
    public async Task CancelledCachedLoadReleasesHeldDirectoryHandles(CancellationToken ct)
    {
        await WithProcessPath(null, async appDirectory =>
        {
            _ = MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var abi = new LoaderTestAbi { FakeLoadLibrary = true };
            using MsalRuntimeProvisioner provisioner = NewProvisioner(appDirectory, (path, _, _, load) =>
            {
                if (load && Path.GetFileName(path) == "msalruntime.dll")
                {
                    entered.Set();
                    release.Wait(ct);
                }

                return new AuthenticodeVerifier.Outcome(true, false, null);
            }, abi);
            using var cancellation = new CancellationTokenSource();
            Task<M365BrokerResult<M365BackendInstallState>> install =
                provisioner.InstallAsync(null, cancellation.Token).AsTask();
            await Task.Run(() => entered.Wait(ct), ct);
            await cancellation.CancelAsync();
            await Assert.That(async () => await install.WaitAsync(TimeSpan.FromSeconds(1), ct))
                .Throws<OperationCanceledException>();
            try
            {
                release.Set();
                await WaitForInstallsAsync(provisioner, ct);
                await Assert.That(provisioner.GetInstallState().Kind).IsNotEqualTo(M365InstallKind.Installed);
                string native = Path.Combine(appDirectory, "native");
                Directory.Delete(native, recursive: true);
                await Assert.That(Directory.Exists(native)).IsFalse();
            }
            finally
            {
                release.Set();
            }
        });
    }

    private static async Task WaitForInstallsAsync(MsalRuntimeProvisioner provisioner, CancellationToken ct)
    {
        while (provisioner.ActiveInstalls != 0)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Yield();
        }
    }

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
