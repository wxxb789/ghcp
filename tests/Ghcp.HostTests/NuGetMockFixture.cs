using System.Net;
using System.Security.Cryptography.X509Certificates;
using Ghcp.MockUpstream;
using Ghcp.MockUpstream.Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.HostTests;

internal sealed class NuGetMockFixture : IAsyncDisposable
{
    private WebApplication? app;
    private X509Certificate2? rootA;
    private X509Certificate2? rootB;
    private X509Certificate2? tlsLeaf;

    internal NuGetMockFixture()
    {
        Home = HostFixture.NewTempDirectory("ghcp-nuget-mock");
        RootAPath = Path.Combine(Home, "ca-a.pem");
        RootBPath = Path.Combine(Home, "ca-b.pem");
        LogPath = Path.Combine(Home, "nuget.log");
        ProxyLogPath = Path.Combine(Home, "proxy.log");
    }

    internal string Home { get; }
    internal string RootAPath { get; }
    internal string RootBPath { get; }
    internal string LogPath { get; }
    internal string ProxyLogPath { get; }
    internal string HttpUrl { get; private set; } = "";
    internal string HttpsUrl { get; private set; } = "";
    internal MockNuGetFeed Feed => app!.Services.GetRequiredService<MockNuGetFeed>();

    internal async Task StartAsync(
        MockUpstreamOptions template, bool tls = false, CancellationToken ct = default)
    {
        if (tls)
        {
            rootA = TestCertificateAuthority.CreateRoot();
            rootB = TestCertificateAuthority.CreateRoot();
            await File.WriteAllTextAsync(RootAPath, rootA.ExportCertificatePem(), ct);
            await File.WriteAllTextAsync(RootBPath, rootB.ExportCertificatePem(), ct);
            using X509Certificate2 leaf = TestCertificateAuthority.CreateLeaf(rootA);
            tlsLeaf = TestCertificateAuthority.LoadTlsLeaf(leaf);
        }

        var options = template with
        {
            Port = 0,
            TlsPort = tls ? 0 : template.TlsPort,
            ScenariosDirectory = template.ScenariosDirectory,
            NuGetLogPath = template.NuGetLogPath ?? LogPath,
            CaptureDirectory = template.CaptureDirectory ?? Path.Combine(Home, "captures"),
        };
        app = MockUpstreamApplication.Create(options, configureBuilder: null, tlsLeaf);
        await app.StartAsync(ct);
        IServerAddressesFeature addresses = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!;
        HttpUrl = addresses.Addresses.Single(value => value.StartsWith("http:", StringComparison.Ordinal)).TrimEnd('/');
        if (tls)
        {
            HttpsUrl = addresses.Addresses.Single(value => value.StartsWith("https:", StringComparison.Ordinal)).TrimEnd('/');
        }
    }

    internal string FeedUrl(bool fallback, bool tls = false)
    {
        string origin = tls ? HttpsUrl : HttpUrl;
        return fallback
            ? origin + "/api/v2/package/Microsoft.Identity.Client.NativeInterop/0.20.7"
            : origin + "/v3-flatcontainer/microsoft.identity.client.nativeinterop/0.20.7/microsoft.identity.client.nativeinterop.0.20.7.nupkg";
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (app is not null)
            {
                await HostFixture.StopAsync(app);
            }
        }
        finally
        {
            tlsLeaf?.Dispose();
            rootA?.Dispose();
            rootB?.Dispose();
            try
            {
                if (Directory.Exists(Home))
                {
                    Directory.Delete(Home, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
