using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.MockUpstream;

namespace Ghcp.HostTests;

public sealed class MockTlsFrontTests
{
    [Test, Timeout(10_000)]
    public async Task FrontTerminatesTlsForConnectAndServesMockEndpoints(CancellationToken ct)
    {
        int frontPort = HostFixture.FindFreePort();
        string directory = HostFixture.NewTempDirectory("ghcp-tls-front");
        await using HostMockServer mock = await HostMockServer.StartAsync(
            tlsFrontPort: frontPort,
            tlsFrontDirectory: directory);
        string caPath = Path.Combine(directory, "ca-a.pem");
        await Assert.That(File.Exists(caPath)).IsTrue();

        using UpstreamTrustAnchors anchors = await UpstreamTrustAnchors.LoadAsync(caPath, "GHCP_EXTRA_CA_CERTS", ct)
            ?? throw new InvalidOperationException("test CA was not created");
        using var handler = new SocketsHttpHandler
        {
            UseProxy = true,
            Proxy = new WebProxy("http://127.0.0.1:" + frontPort),
        };
        anchors.Apply(handler);
        using var client = new HttpClient(handler);

        using var versionRequest = new HttpRequestMessage(
            HttpMethod.Get,
            "https://aur.archlinux.org/cgit/aur.git/plain/PKGBUILD?h=visual-studio-code-bin");
        using HttpResponseMessage versionResponse = await client.SendAsync(versionRequest, ct);
        await Assert.That(versionResponse.IsSuccessStatusCode).IsTrue();
        string pkgbuild = await versionResponse.Content.ReadAsStringAsync(ct);
        await Assert.That(pkgbuild.Contains("pkgver=1.999.888", StringComparison.Ordinal)).IsTrue();

        using var tokenRequest = new HttpRequestMessage(
            HttpMethod.Get,
            "https://api.github.com" + MockEndpointMap.TokenPath);
        tokenRequest.Headers.TryAddWithoutValidation("Authorization", "token " + MockCredentials.GitHubToken);
        using HttpResponseMessage tokenResponse = await client.SendAsync(tokenRequest, ct);
        await Assert.That(tokenResponse.IsSuccessStatusCode).IsTrue();
        using JsonDocument tokenBody = JsonDocument.Parse(await tokenResponse.Content.ReadAsStringAsync(ct));
        await Assert.That(tokenBody.RootElement.GetProperty("token").GetString()).IsEqualTo(MockCredentials.CopilotBearer);
    }

    [Test, Timeout(10_000)]
    public async Task StampEventsEmbedsAFixedWidthSendMarker(CancellationToken ct)
    {
        await using HostMockServer stamped = await HostMockServer.StartAsync(stampEvents: true);
        string stampedBody = await PostStreamAsync(stamped, ct);
        await Assert.That(stampedBody.Contains(MockEventStamper.MarkerPrefix, StringComparison.Ordinal)).IsTrue();
        int markerStart = stampedBody.IndexOf(MockEventStamper.MarkerPrefix, StringComparison.Ordinal);
        int digitsStart = markerStart + MockEventStamper.MarkerPrefix.Length;
        await Assert.That(digitsStart + MockEventStamper.TicksDigits + MockEventStamper.MarkerSuffix.Length)
            .IsLessThanOrEqualTo(stampedBody.Length);
        for (int index = 0; index < MockEventStamper.TicksDigits; index++)
        {
            await Assert.That(char.IsAsciiDigit(stampedBody[digitsStart + index])).IsTrue();
        }
        await Assert.That(stampedBody.Substring(
                digitsStart + MockEventStamper.TicksDigits,
                MockEventStamper.MarkerSuffix.Length))
            .IsEqualTo(MockEventStamper.MarkerSuffix);

        await using HostMockServer plain = await HostMockServer.StartAsync();
        string plainBody = await PostStreamAsync(plain, ct);
        await Assert.That(plainBody.Contains(MockEventStamper.MarkerPrefix, StringComparison.Ordinal)).IsFalse();
    }

    private static async Task<string> PostStreamAsync(HostMockServer mock, CancellationToken ct)
    {
        byte[] requestBytes = Encoding.UTF8.GetBytes(
            """{"model":"gpt-4.1","messages":[{"role":"user","content":"hello"}],"max_completion_tokens":64,"stream":true}""");
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, mock.Url + MockEndpointMap.ChatPath)
        {
            Content = new ByteArrayContent(requestBytes),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + MockCredentials.CopilotBearer);
        request.Headers.TryAddWithoutValidation("copilot-integration-id", MockCredentials.IntegrationId);
        using HttpResponseMessage response = await client.SendAsync(request, ct);
        await Assert.That(response.IsSuccessStatusCode).IsTrue();
        return await response.Content.ReadAsStringAsync(ct);
    }
}
