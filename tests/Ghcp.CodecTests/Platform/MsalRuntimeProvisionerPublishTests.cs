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
        LoaderTestAbi? abi = null,
        Func<string, MsalRuntimePins.Entry, MsalRuntimeModule>? loaderFactory = null) =>
        new(
            appDirectory,
            () => throw new InvalidOperationException("no client expected"),
            TimeProvider.System,
            abi ?? new LoaderTestAbi { FakeLoadLibrary = true },
            pin: MsalRuntimePins.X64,
            revocation: AuthenticodeVerifier.RevocationMode.None,
            verifier: verifier,
            loaderFactory: loaderFactory);

    [Test, RunOn(OS.Windows), NotInParallel, Timeout(10_000)]
    public async Task ConcurrentColdProbesKeepOneModuleAndDiscardTheDuplicate(CancellationToken ct)
    {
        await WithProcessPath(null, async appDirectory =>
        {
            _ = MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
            using var both = new Barrier(2);
            var abi = new LoaderTestAbi { FakeLoadLibrary = true };
            var loads = new List<MsalRuntimeModule>();
            using MsalRuntimeProvisioner provisioner = NewProvisioner(
                appDirectory,
                (_, _, _, _) => new AuthenticodeVerifier.Outcome(true, false, null),
                abi,
                (path, _) =>
                {
                    // Both probes are inside the load before either may publish: the cold check has
                    // already passed for both, so the duplicate path is exercised every run.
                    both.SignalAndWait(ct);
                    nint first = OpenDirectory(abi, appDirectory);
                    nint second = OpenDirectory(abi, appDirectory);
                    var module = new MsalRuntimeModule(
                        0x6000, path, MsalRuntimePins.Version,
                        new MsalRuntimeModuleHandles(abi, [first, second]));
                    lock (loads)
                    {
                        loads.Add(module);
                    }

                    return module;
                });
            Task<M365BrokerResult<MsalRuntimeModule>>[] probes =
            [
                Task.Run(async () => await provisioner.AcquireModuleAsync(ct), ct),
                Task.Run(async () => await provisioner.AcquireModuleAsync(ct), ct),
            ];

            try
            {
                M365BrokerResult<MsalRuntimeModule>[] results = await Task.WhenAll(probes).WaitAsync(ct);
                await Assert.That(results.All(result => result.Failure is null)).IsTrue();
                await Assert.That(ReferenceEquals(results[0].Value, results[1].Value)).IsTrue();
                await Assert.That(loads.Count).IsEqualTo(2);
                // The losing probe's image and directory handles are discarded; only the winner keeps its own.
                await Assert.That(loads.Count(module => module.Handles!.Count == 0)).IsEqualTo(1);
                await Assert.That(results[0].Value!.Handles!.Count).IsEqualTo(2);
                await Assert.That(abi.LiveDirectoryHandles).IsEqualTo(2);
            }
            finally
            {
                foreach (MsalRuntimeModule module in loads)
                {
                    module.Handles?.Dispose();
                }
            }

            await Assert.That(abi.LiveDirectoryHandles).IsEqualTo(0);
        });
    }

    [Test, RunOn(OS.Windows), NotInParallel, Timeout(10_000)]
    public async Task StaleColdProbeFailureReportsTheStateThatActuallyWon(CancellationToken ct)
    {
        await WithProcessPath(null, async appDirectory =>
        {
            string finalPath = MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
            using var failing = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var winner = new MsalRuntimeModule(0x6000, finalPath, MsalRuntimePins.Version);
            int loads = 0;
            using MsalRuntimeProvisioner provisioner = NewProvisioner(
                appDirectory,
                (_, _, _, _) => new AuthenticodeVerifier.Outcome(true, false, null),
                loaderFactory: (path, _) =>
                {
                    if (Interlocked.Increment(ref loads) == 1)
                    {
                        failing.Set();
                        release.Wait(ct);
                        throw new InvalidOperationException("stale probe failed");
                    }

                    return winner;
                });

            Task<M365BrokerResult<MsalRuntimeModule>> stale =
                Task.Run(async () => await provisioner.AcquireModuleAsync(ct), ct);
            await Task.Run(() => failing.Wait(ct), ct);
            M365BrokerResult<MsalRuntimeModule> published = await provisioner.AcquireModuleAsync(ct);
            try
            {
                release.Set();
                M365BrokerResult<MsalRuntimeModule> loser = await stale.WaitAsync(ct);

                // The failing probe must not start a backoff over the module a peer just published.
                await Assert.That(ReferenceEquals(published.Value, winner)).IsTrue();
                await Assert.That(ReferenceEquals(loser.Value, winner)).IsTrue();
                await Assert.That(loser.Failure).IsNull();
                await Assert.That(provisioner.GetInstallState().Kind).IsEqualTo(M365InstallKind.Installed);
            }
            finally
            {
                release.Set();
            }
        });
    }

    [Test, RunOn(OS.Windows), NotInParallel, Timeout(10_000)]
    public async Task CancelledColdProbeFailureNeverReportsTheStateAPeerPublished(CancellationToken ct)
    {
        await WithProcessPath(null, async appDirectory =>
        {
            string finalPath = MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
            using var failing = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var winner = new MsalRuntimeModule(0x6000, finalPath, MsalRuntimePins.Version);
            int loads = 0;
            using MsalRuntimeProvisioner provisioner = NewProvisioner(
                appDirectory,
                (_, _, _, _) => new AuthenticodeVerifier.Outcome(true, false, null),
                loaderFactory: (path, _) =>
                {
                    if (Interlocked.Increment(ref loads) == 1)
                    {
                        failing.Set();
                        release.Wait(ct);
                        throw new InvalidOperationException("stale probe failed");
                    }

                    return winner;
                });
            using var cancellation = new CancellationTokenSource();
            Task<M365BrokerResult<MsalRuntimeModule>> stale =
                Task.Run(async () => await provisioner.AcquireModuleAsync(cancellation.Token), ct);
            await Task.Run(() => failing.Wait(ct), ct);
            M365BrokerResult<MsalRuntimeModule> published = await provisioner.AcquireModuleAsync(ct);
            try
            {
                cancellation.Cancel();
                release.Set();
                M365BrokerResult<MsalRuntimeModule> loser = await stale.WaitAsync(ct);

                // The peer's publish bumped the generation, but a cancelled probe reports its own
                // cancellation instead of the state that peer published.
                await Assert.That(ReferenceEquals(published.Value, winner)).IsTrue();
                await Assert.That(loser.Failure?.Class).IsEqualTo(M365FailureClass.Cancelled);
                await Assert.That(loser.Value).IsNull();
            }
            finally
            {
                release.Set();
            }
        });
    }

    [Test, RunOn(OS.Windows), NotInParallel, Timeout(10_000)]
    public async Task CancelledColdProbeNeverPublishesAndClosesItsHandles(CancellationToken ct)
    {
        await WithProcessPath(null, async appDirectory =>
        {
            _ = MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var abi = new LoaderTestAbi { FakeLoadLibrary = true };
            using MsalRuntimeProvisioner provisioner = NewProvisioner(appDirectory, (_, _, _, load) =>
            {
                if (load)
                {
                    entered.Set();
                    release.Wait(ct);
                }

                return new AuthenticodeVerifier.Outcome(true, false, null);
            }, abi);
            using var cancellation = new CancellationTokenSource();
            Task<M365BrokerResult<MsalRuntimeModule>> pending =
                Task.Run(async () => await provisioner.AcquireModuleAsync(cancellation.Token), ct);
            await Task.Run(() => entered.Wait(ct), ct);
            await cancellation.CancelAsync();
            try
            {
                release.Set();
                await Assert.That(async () => await pending.WaitAsync(ct)).Throws<OperationCanceledException>();
            }
            finally
            {
                release.Set();
            }

            await Assert.That(provisioner.GetInstallState().Kind).IsEqualTo(M365InstallKind.NotInstalled);
            await Assert.That((string?)ProcessPath.GetValue(null)).IsNull();
            await Assert.That(abi.LiveDirectoryHandles).IsEqualTo(0);
            // The cancellation happened during signature verification before LoadLibraryExW: with the
            // pre-map cancellation check in LoadCore, the DLL is never mapped at all (0 loads, 0 frees).
            await Assert.That(abi.LoadLibraryCalls.Count).IsEqualTo(0);
            await Assert.That(abi.FreeLibraryCalls.Count).IsEqualTo(0);
        });
    }

    private static nint OpenDirectory(MsalRuntimeAbi abi, string path)
    {
        const uint ReadAttributes = 0x00000080;
        const uint ShareAll = 0x00000007;
        const uint OpenExisting = 3;
        const uint BackupSemantics = 0x02000000;
        return abi.CreateFileW(path, ReadAttributes, ShareAll, 0, OpenExisting, BackupSemantics, 0);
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
            // Synchronous cancel: the waiter's abandonment is recorded before the verifier is released.
            cancellation.Cancel();
            await Assert.That(async () => await install.WaitAsync(TimeSpan.FromSeconds(1), TimeProvider.System, ct))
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
