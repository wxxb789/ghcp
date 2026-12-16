using System.Net;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.HostTests.Platform;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.HostTests;

public sealed class UpstreamTrustProxyHopTests
{
    [Test]
    [Timeout(10_000)]
    public async Task CharacterizeAnHttpsProxyHopBeforeAnyOriginConnection(CancellationToken ct)
    {
        TrustStoreSnapshot snapshot = TrustStoreSnapshot.Capture();
        await using var fixture = new UpstreamTransportFixture();
        await fixture.StartMockAsync(ct, tls: true);
        using UpstreamTrustAnchors? anchors = await UpstreamTrustAnchors.LoadAsync(fixture.RootA, "GHCP_EXTRA_CA_CERTS", ct);
        var results = new List<HttpRequestError>();
        foreach (UpstreamTrustAnchors? trust in new[] { null, anchors })
        {
            var services = new ServiceCollection();
            services.AddLogging();
            CopilotHttpClientSetup.AddCopilotClient(
                services, null, new WebProxy(fixture.MockUrl), OutboundGuard.Configure, trust);
            await using ServiceProvider provider = services.BuildServiceProvider();
            using HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(CopilotHttpClientSetup.ClientName);
            var failure = await Assert.ThrowsAsync<HttpRequestException>(
                () => client.GetAsync("https://127.0.0.1:1/", ct));
            results.Add(failure!.HttpRequestError);
        }

        Console.WriteLine($"HTTPS proxy hop; no bundle: {results[0]}; matching bundle: {results[1]}");
        await Assert.That(results[0]).IsEqualTo(HttpRequestError.SecureConnectionError);
        await Assert.That(results[1] is HttpRequestError.SecureConnectionError or HttpRequestError.ProxyTunnelError).IsTrue();
        snapshot.Verify();
    }
}
