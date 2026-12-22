using System.Net;
using System.Runtime.Versioning;
using Ghcp.Platform;
using Ghcp.Platform.Windows;
using TUnit.Core.Enums;

namespace Ghcp.CodecTests.Platform;

[SupportedOSPlatform("windows")]
public sealed class MsalRuntimeProvisionerInstallTests
{
    private static readonly Uri LoopbackFeed = new("http://127.0.0.1:1/package");

    [Test, RunOn(OS.Windows), NotInParallel, Timeout(30_000)]
    [Arguments(true)]
    [Arguments(false)]
    public async Task LastWaiterCancellationDecidesWhetherTheFinalFileIsPlaced(bool cancel, CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        try
        {
            byte[] package = await File.ReadAllBytesAsync(MsalRuntimeTestSupport.CachedPackage(), ct);
            using var reached = new ManualResetEventSlim();
            using var proceed = new ManualResetEventSlim();
            var abi = new LoaderTestAbi { FakeLoadLibrary = true };
            using var provisioner = new MsalRuntimeProvisioner(
                appDirectory,
                () => new HttpClient(new PinnedPackageHandler(package)),
                TimeProvider.System,
                abi,
                pin: MsalRuntimePins.X64,
                revocation: AuthenticodeVerifier.RevocationMode.None,
                primaryFeed: LoopbackFeed,
                fallbackFeed: LoopbackFeed,
                verifier: (_, _, _, _) => new AuthenticodeVerifier.Outcome(true, false, null),
                beforeCommit: () =>
                {
                    // Inside the window between the cancellation check and the final move.
                    reached.Set();
                    proceed.Wait(ct);
                });
            using var cancellation = new CancellationTokenSource();
            Task<M365BrokerResult<M365BackendInstallState>> install =
                provisioner.InstallAsync(null, cancellation.Token).AsTask();
            await Task.Run(() => reached.Wait(ct), ct);

            if (cancel)
            {
                await cancellation.CancelAsync();
                // The single waiter is told the install was cancelled before the final commit may run.
                await Assert.That(async () => await install.WaitAsync(ct)).Throws<OperationCanceledException>();
            }

            try
            {
                proceed.Set();
                M365BrokerResult<M365BackendInstallState>? committed =
                    cancel ? null : await install.WaitAsync(ct);
                await WaitForInstallsAsync(provisioner, ct);
                await Assert.That(File.Exists(provisioner.FinalPath)).IsEqualTo(!cancel);
                await Assert.That(provisioner.GetInstallState().Kind).IsEqualTo(
                    cancel ? M365InstallKind.NotInstalled : M365InstallKind.Installed);
                // A cancelled install never even maps the image; a committed one publishes it.
                await Assert.That(abi.LoadLibraryCalls.Count).IsEqualTo(cancel ? 0 : 1);
                if (committed is not null)
                {
                    await Assert.That(committed.Value?.Kind).IsEqualTo(M365InstallKind.Installed);
                }
            }
            finally
            {
                proceed.Set();
            }
        }
        finally
        {
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }
    }

    private static async Task WaitForInstallsAsync(MsalRuntimeProvisioner provisioner, CancellationToken ct)
    {
        while (provisioner.ActiveInstalls != 0)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Yield();
        }
    }

    private sealed class PinnedPackageHandler(byte[] package) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(package),
            });
        }
    }
}
