using System.Runtime.Versioning;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.MockUpstream;
using Ghcp.Platform;
using Ghcp.Platform.Windows;
using Microsoft.Extensions.DependencyInjection;
using TUnit.Core.Enums;

namespace Ghcp.HostTests;

[SupportedOSPlatform("windows")]
public sealed class MsalRuntimeInstallPolicyTests
{
    [Test, RunOn(OS.Windows), Timeout(10_000)]
    [Arguments("acquire")]
    [Arguments("existing")]
    [Arguments("collision")]
    public async Task OnlyNewImageUsesOnlineRevocation(string scenario, CancellationToken ct)
    {
        await using var fixture = new InstallFixture();
        await fixture.StartAsync(ct);
        var calls = new List<(bool Final, AuthenticodeVerifier.RevocationMode Mode, bool Load)>();
        using MsalRuntimeProvisioner provisioner = fixture.Create((path, _, mode, load) =>
        {
            bool final = Path.GetFileName(path) == "msalruntime.dll";
            calls.Add((final, mode, load));
            if (scenario == "collision" && !final)
            {
                File.Copy(path, Path.Combine(Path.GetDirectoryName(path)!, "msalruntime.dll"));
            }

            return new AuthenticodeVerifier.Outcome(true, false, null);
        });
        if (scenario != "collision")
        {
            WindowsTestDirectory.CreateProtectedTree(
                fixture.Directory,
                Path.GetRelativePath(fixture.Directory, Path.GetDirectoryName(provisioner.FinalPath)!));
            await File.WriteAllBytesAsync(provisioner.FinalPath, SyntheticMsalPackage.DefaultImage(), ct);
        }

        M365BrokerFailure? failure = scenario == "acquire"
            ? (await provisioner.AcquireModuleAsync(ct)).Failure
            : (await provisioner.InstallAsync(null, ct)).Failure;
        var online = AuthenticodeVerifier.RevocationMode.Online;
        (bool, AuthenticodeVerifier.RevocationMode, bool)[] expected = scenario == "collision"
            ? [(false, online, false), (true, online, true)]
            : [(true, online, true)];
        await Assert.That(failure).IsNull();
        await Assert.That(string.Join(";", calls)).IsEqualTo(string.Join(";", expected));
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task InstallReportsRevocationOfflineAfterTheLicenseNotice(CancellationToken ct)
    {
        await using var fixture = new InstallFixture();
        await fixture.StartAsync(ct);
        using MsalRuntimeProvisioner provisioner = fixture.Create((_, _, mode, load) =>
            AuthenticodeVerifier.MapResult(unchecked((int)0x80092013), mode, load));
        var notices = new List<string>();
        var result = await provisioner.InstallAsync(notices.Add, ct);
        string license = "ghcp fetches Microsoft.Identity.Client.NativeInterop " + MsalRuntimePins.Version +
            " from nuget.org under the Microsoft Software License Terms: https://www.nuget.org/packages/" +
            "Microsoft.Identity.Client.NativeInterop/" + MsalRuntimePins.Version + "/License";
        await Assert.That((result.Failure, result.Value?.Kind, string.Join("\n", notices)))
            .IsEqualTo(((M365BrokerFailure?)null, (M365InstallKind?)M365InstallKind.Installed,
                license + "\nMSALRuntime signature warning: revocation could not be checked"));
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task ConcurrentInstallerDoesNotDeletePeersClosedPackage(CancellationToken ct)
    {
        await using var fixture = new InstallFixture();
        await fixture.StartAsync(ct);
        var ready = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        using MsalRuntimeProvisioner first = fixture.Create((path, _, _, load) =>
        {
            if (!load && Path.GetFileName(path) != "msalruntime.dll")
            {
                string package = Directory.GetFiles(Path.GetDirectoryName(path)!, ".tmp-*")
                    .Single(candidate => candidate != path);
                ready.TrySetResult(package);
                resume.Wait(ct);
            }

            return new AuthenticodeVerifier.Outcome(true, false, null);
        });
        using MsalRuntimeProvisioner second = fixture.Create((_, _, _, _) =>
            new AuthenticodeVerifier.Outcome(true, false, null));
        Task<M365BrokerResult<M365BackendInstallState>> pending = Task.Run(
            async () => await first.InstallAsync(null, ct), ct);
        M365BrokerResult<M365BackendInstallState> other;
        bool peerPackagePresent;
        try
        {
            string peerPackage = await ready.Task.WaitAsync(ct);
            other = await second.InstallAsync(null, ct);
            peerPackagePresent = File.Exists(peerPackage);
        }
        finally
        {
            resume.Set();
            await pending;
        }

        var firstResult = await pending;
        string remaining = string.Join(",", Directory.GetFiles(Path.GetDirectoryName(first.FinalPath)!)
            .Select(Path.GetFileName).Order());
        await Assert.That((peerPackagePresent, firstResult.Value?.Kind, other.Value?.Kind, remaining))
            .IsEqualTo((true, (M365InstallKind?)M365InstallKind.Installed,
                (M365InstallKind?)M365InstallKind.Installed, "msalruntime.dll"));
    }

    private sealed class InstallFixture : IAsyncDisposable
    {
        private readonly NuGetMockFixture mock = new();
        private readonly (byte[] Package, MsalRuntimePins.Entry Pin, string Hash) package = SyntheticMsalPackage.Create();
        private readonly string directory = WindowsTestDirectory.New();
        private ServiceProvider clients = null!;

        internal string Directory => directory;

        internal async Task StartAsync(CancellationToken ct)
        {
            string path = Path.Combine(mock.Home, "synthetic.nupkg");
            await File.WriteAllBytesAsync(path, package.Package, ct);
            await mock.StartAsync(new MockUpstreamOptions
            {
                Port = 0,
                ScenariosDirectory = HostFixture.ScenariosDirectory(),
                NuGetPackagePath = path,
            }, ct: ct);
            var services = new ServiceCollection();
            CopilotHttpClientSetup.AddUpstreamClients(services, null, null, OutboundGuard.Configure, null);
            clients = services.BuildServiceProvider();
        }

        internal MsalRuntimeProvisioner Create(
            Func<string, nint, AuthenticodeVerifier.RevocationMode, bool, AuthenticodeVerifier.Outcome> verifier) =>
            new(directory, () => clients.GetRequiredService<MsalRuntimeHttpClient>()(), TimeProvider.System,
                pin: package.Pin,
                revocation: AuthenticodeVerifier.RevocationMode.Online,
                primaryFeed: new Uri(mock.FeedUrl(false)),
                fallbackFeed: new Uri(mock.FeedUrl(true)),
                packageSha256: package.Hash,
                verifier: verifier,
                loaderFactory: (path, _) => new MsalRuntimeModule(0x9001, path, MsalRuntimePins.Version));

        public async ValueTask DisposeAsync()
        {
            clients?.Dispose();
            await mock.DisposeAsync();
            WindowsTestDirectory.Delete(directory);
        }
    }
}
