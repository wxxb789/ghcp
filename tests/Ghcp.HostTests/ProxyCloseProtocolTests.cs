using System.Net;
using Ghcp.MockUpstream;

namespace Ghcp.HostTests;

public sealed class ProxyCloseProtocolTests
{
    [Test, Timeout(10_000)]
    public async Task AProxyAuthenticationChallengeAnnouncesClose(CancellationToken ct)
    {
        using var log = ProxyLogDirectory.Create("proxy-close-407");
        await using MockConnectProxy proxy = MockConnectProxy.Start(0, log.Path, requiredAuthorization: "Bearer mock");
        using HttpClient client = ClientThrough(proxy);

        using HttpResponseMessage response = await client.GetAsync("http://127.0.0.1:9/", ct);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.ProxyAuthenticationRequired);
        await Assert.That(response.Headers.ConnectionClose).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task ARefusedTunnelAnnouncesClose(CancellationToken ct)
    {
        using var log = ProxyLogDirectory.Create("proxy-close-502");
        await using MockConnectProxy proxy = MockConnectProxy.Start(0, log.Path);
        using HttpClient client = ClientThrough(proxy);

        using HttpResponseMessage response = await client.GetAsync("http://example.invalid/", ct);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadGateway);
        await Assert.That(response.Headers.ConnectionClose).IsTrue();
    }

    private static HttpClient ClientThrough(MockConnectProxy proxy) =>
        new(new SocketsHttpHandler
        {
            Proxy = new WebProxy($"http://127.0.0.1:{proxy.Port}"),
            UseProxy = true,
        });
}
