using System.Net;
using System.Text;
using Ghcp.HostTests.Platform;
using Ghcp.MockUpstream;

namespace Ghcp.HostTests;

public sealed class Socks5HandshakeTests
{
    private static TrustStoreSnapshot? _snapshot;

    [Before(Class)]
    public static void SnapshotStores() => _snapshot = TrustStoreSnapshot.Capture();

    [After(Class)]
    public static void VerifyStores() => _snapshot!.Verify();

    [Test]
    [Arguments("noAuth")]
    [Arguments("selectFirst")]
    [Arguments("forcePassword")]
    [Arguments("localhost")]
    [Timeout(10_000)]
    public async Task ProductHandshakePinsMethodsCredentialsAndAddressType(string mode, CancellationToken ct)
    {
        await using var fixture = new UpstreamTransportFixture();
        await fixture.StartMockAsync(ct, localhost: mode == "localhost");
        string? required = mode == "forcePassword" ? "u@:p" : null;
        await using MockConnectProxy proxy = MockConnectProxy.Start(0, fixture.ProxyLog, requiredSocksCredentials: required);
        bool credentials = mode is "selectFirst" or "forcePassword";
        string userInfo = credentials ? "%75%40:%70@" : "";
        var result = await fixture.RunStartAsync(new()
        {
            ["GHCP_USE_ENV_PROXY"] = "1",
            [mode == "forcePassword" ? "HTTP_PROXY" : "ALL_PROXY"] =
                $"{(mode == "forcePassword" ? "socks" : "socks5")}://{userInfo}127.0.0.1:{proxy.Port}",
        }, ct);

        await Assert.That(result.Exit).IsEqualTo(0);
        await Assert.That(result.Status).IsEqualTo(HttpStatusCode.OK);
        byte[] expected = await File.ReadAllBytesAsync(UpstreamTransportFixture.ScenarioFile("response.json"), ct);
        await Assert.That(result.Body.SequenceEqual(expected)).IsTrue();

        string authority = new Uri(fixture.MockUrl).Authority;
        string loopback = new UriBuilder(fixture.MockUrl) { Host = "127.0.0.1" }.Uri.Authority;
        string greeting = credentials ? "05020002" : "050100";
        MockProxyEntry CreateEntry(string target, byte addressType) => new(
            "SOCKS5", target, null, required is null ? null : "u@", required is null ? null : "p",
            greeting, required is null ? null : "010275400170", addressType);
        MockProxyEntry[] expectedEntries = mode == "localhost"
            ? [CreateEntry(authority, 3), CreateEntry(loopback, 1)]
            : [CreateEntry(authority, 1)];
        await Assert.That(proxy.Entries.Distinct().SequenceEqual(expectedEntries)).IsTrue();

        foreach (string path in new[] { MockEndpointMap.TokenPath, MockEndpointMap.ModelsPath, MockEndpointMap.ChatPath })
        {
            await Assert.That(fixture.Control.GetPathCount(path)).IsEqualTo(1);
        }

        string console = result.Output + result.Error;
        await Assert.That(console.Contains("u:p", StringComparison.Ordinal)
            || console.Contains("dTpw", StringComparison.Ordinal)
            || console.Contains("%75%40:%70", StringComparison.Ordinal)
            || console.Contains("u@:p", StringComparison.Ordinal)
            || console.Contains("dUA6cA==", StringComparison.Ordinal)
            || console.Contains(MockCredentials.GitHubToken, StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    [Arguments("")]
    [Arguments("u:wrong@")]
    [Timeout(10_000)]
    public async Task MissingOrWrongCredentialsNeverReachTheOrigin(string userInfo, CancellationToken ct)
    {
        await using var fixture = new UpstreamTransportFixture();
        await fixture.StartMockAsync(ct);
        await using MockConnectProxy proxy = MockConnectProxy.Start(
            0, fixture.ProxyLog, requiredSocksCredentials: "u:p");
        var result = await fixture.RunStartAsync(new()
        {
            ["GHCP_USE_ENV_PROXY"] = "1",
            ["ALL_PROXY"] = $"socks5://{userInfo}127.0.0.1:{proxy.Port}",
        }, ct);
        await Assert.That(result.Exit).IsEqualTo(1);
        await Assert.That(result.Status).IsNull();
        await Assert.That(proxy.SocksRelayCount).IsEqualTo(0);
        await Assert.That(fixture.Control.GetPathCount(MockEndpointMap.TokenPath)).IsEqualTo(0);
        await Assert.That((result.Output + result.Error).Contains("u:wrong", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    [Timeout(10_000)]
    public async Task ConnectRejectionAtRequestTimeDoesNotFallBackToDirect(CancellationToken ct)
    {
        await using var fixture = new UpstreamTransportFixture();
        await fixture.StartMockAsync(ct);
        await using MockConnectProxy proxy = MockConnectProxy.Start(0, fixture.ProxyLog);
        int before = 0;
        var result = await fixture.RunStartAsync(new()
        {
            ["GHCP_USE_ENV_PROXY"] = "1",
            ["ALL_PROXY"] = $"socks5://127.0.0.1:{proxy.Port}",
        }, ct, beforeChat: () =>
        {
            before = proxy.Entries.Count;
            proxy.RefuseNewSocksConnections();
            return Task.CompletedTask;
        });
        await Assert.That(result.Exit).IsEqualTo(0);
        await Assert.That(result.Status).IsEqualTo(HttpStatusCode.InternalServerError);
        await Assert.That(Encoding.UTF8.GetString(result.Body)).IsEqualTo(
            """{"error":{"message":"net_http_proxy_tunnel_error","type":"error"}}""");
        await Assert.That(proxy.Entries.Count > before).IsTrue();
        await Assert.That(proxy.SocksRelayCount).IsEqualTo(before);
        await Assert.That(fixture.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(0);
    }
}
