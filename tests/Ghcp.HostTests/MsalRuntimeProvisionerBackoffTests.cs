using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Platform;
using Ghcp.Platform.Windows;
using Microsoft.Extensions.DependencyInjection;
using TUnit.Core.Enums;

namespace Ghcp.HostTests;

[SupportedOSPlatform("windows")]
public sealed class MsalRuntimeProvisionerBackoffTests
{
    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task BackgroundInstallHonorsFailureBackoffAndStartsNoDownload(CancellationToken ct)
    {
        using ServiceProvider clients = Clients();
        string appDirectory = WindowsTestDirectory.New();
        try
        {
            int closedPort;
            using (var listener = new TcpListener(IPAddress.Loopback, 0))
            {
                listener.Start();
                closedPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            }

            (_, MsalRuntimePins.Entry pin, string packageHash) = SyntheticMsalPackage.Create();
            var clock = new ObservingFakeTimeProvider(DateTimeOffset.UnixEpoch);
            int clientCalls = 0;
            using var provisioner = new MsalRuntimeProvisioner(
                appDirectory,
                () =>
                {
                    clientCalls++;
                    return clients.GetRequiredService<MsalRuntimeHttpClient>()();
                },
                clock,
                pin: pin,
                backoff: TimeSpan.FromMinutes(10),
                revocation: AuthenticodeVerifier.RevocationMode.None,
                primaryFeed: new Uri($"http://127.0.0.1:{closedPort}/v3-flatcontainer/x"),
                // Both feeds stay on loopback: the fallback is never allowed to reach a real host.
                fallbackFeed: new Uri($"http://127.0.0.1:{closedPort}/v2/package/x"),
                packageSha256: packageHash,
                verifier: (_, _, _, _) => new AuthenticodeVerifier.Outcome(true, false, null),
                loaderFactory: (path, _) => new MsalRuntimeModule(0x9001, path, MsalRuntimePins.Version));

            M365BrokerResult<M365BackendInstallState> failed = await provisioner.InstallAsync(null, ct);
            await Assert.That(failed.Failure?.Cause).IsEqualTo("could not read package: connection");
            int afterFailure = clientCalls;
            await Assert.That(afterFailure).IsEqualTo(1);
            await Assert.That(provisioner.GetInstallState().Kind).IsEqualTo(M365InstallKind.Failed);

            M365BrokerResult<MsalRuntimeModule> acquired = await provisioner.AcquireModuleAsync(ct);
            await Assert.That(acquired.Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);

            M365BrokerResult<M365BackendInstallState> background =
                await provisioner.InstallInBackgroundAsync(null, ct);
            await Assert.That((background.Failure?.Class, background.Failure?.Cause))
                .IsEqualTo(((M365FailureClass?)M365FailureClass.Unavailable,
                    (string?)"could not read package: connection"));
            await Assert.That((clientCalls, provisioner.ActiveInstalls)).IsEqualTo((afterFailure, 0));
            await Assert.That(provisioner.GetInstallState().Kind).IsEqualTo(M365InstallKind.Failed);

            // An explicit install is the operator's request and is never gated by the backoff.
            M365BrokerResult<M365BackendInstallState> explicitInstall =
                await provisioner.InstallAsync(null, ct);
            await Assert.That(explicitInstall.Failure?.Cause).IsEqualTo("could not read package: connection");
            await Assert.That(clientCalls).IsGreaterThan(afterFailure);
        }
        finally
        {
            WindowsTestDirectory.Delete(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task AlreadyCancelledInstallReturnsCancelledWithoutStartingAFlight(CancellationToken ct)
    {
        string appDirectory = WindowsTestDirectory.New();
        try
        {
            (_, MsalRuntimePins.Entry pin, string packageHash) = SyntheticMsalPackage.Create();
            int clientCalls = 0;
            using var provisioner = new MsalRuntimeProvisioner(
                appDirectory,
                () =>
                {
                    clientCalls++;
                    throw new InvalidOperationException("no client expected");
                },
                TimeProvider.System,
                pin: pin,
                revocation: AuthenticodeVerifier.RevocationMode.None,
                packageSha256: packageHash,
                verifier: (_, _, _, _) => new AuthenticodeVerifier.Outcome(true, false, null),
                loaderFactory: (path, _) => new MsalRuntimeModule(0x9001, path, MsalRuntimePins.Version));
            using var cancellation = new CancellationTokenSource();
            await cancellation.CancelAsync();

            await Assert.That(async () => await provisioner.InstallAsync(null, cancellation.Token).AsTask())
                .Throws<OperationCanceledException>();

            await Assert.That((clientCalls, provisioner.ActiveInstalls)).IsEqualTo((0, 0));
            await Assert.That(provisioner.GetInstallState().Kind).IsEqualTo(M365InstallKind.NotInstalled);
            await Assert.That(Directory.Exists(Path.GetDirectoryName(provisioner.FinalPath)!)).IsFalse();
        }
        finally
        {
            WindowsTestDirectory.Delete(appDirectory);
        }
    }

    private static ServiceProvider Clients()
    {
        var services = new ServiceCollection();
        CopilotHttpClientSetup.AddUpstreamClients(services, null, null, OutboundGuard.Configure, null);
        return services.BuildServiceProvider();
    }
}
