using System.Net.Http.Headers;
using System.Text;

namespace Ghcp.HostTests;

public sealed class UpstreamFailureTests
{
    private static readonly byte[] MockErrorBody =
        Encoding.UTF8.GetBytes("""{"error":{"message":"mock upstream error","type":"upstream_error"}}""");

    [Test]
    [Arguments(500)]
    [Arguments(429)]
    public async Task UpstreamErrorStatusBodyAndDiagnosticsAreForwarded(int status)
    {
        await using TestApp app = await HostFixture.StartAsync(errorStatus: status);
        using HttpResponseMessage response = await PostS1Async(app);
        byte[] body = await response.Content.ReadAsByteArrayAsync();

        await Assert.That((int)response.StatusCode).IsEqualTo(status);
        await Assert.That(body.AsSpan().SequenceEqual(MockErrorBody)).IsTrue();
        await Assert.That(HeaderValue(response, "retry-after")).IsEqualTo("7");
        await Assert.That(HeaderValue(response, "x-ratelimit-remaining")).IsEqualTo("0");
        await Assert.That(HeaderValue(response, "x-github-request-id")).IsEqualTo("mock-request-id-0001");
        await Assert.That(HeaderValue(response, "x-request-id")).IsEqualTo("mock-correlation-0001");
    }

    [Test]
    public async Task RefusedUpstreamConnectionBecomesInternalError()
    {
        await using TestApp app = await HostFixture.StartAsync(refuseChat: true);
        using HttpResponseMessage response = await PostS1Async(app);
        string body = await response.Content.ReadAsStringAsync();

        await Assert.That((int)response.StatusCode).IsEqualTo(500);

        using var document = System.Text.Json.JsonDocument.Parse(body);
        System.Text.Json.JsonElement error = document.RootElement.GetProperty("error");

        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("error");
        await Assert.That(error.GetProperty("message").GetString()!.Contains("Connection refused", StringComparison.Ordinal)).IsTrue();
    }

    private static string HeaderValue(HttpResponseMessage response, string name)
    {
        return response.Headers.TryGetValues(name, out IEnumerable<string>? values)
            ? string.Join(",", values)
            : string.Empty;
    }

    private static async Task<HttpResponseMessage> PostS1Async(TestApp app)
    {
        byte[] requestBytes = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s1", "request.json"));
        var content = new ByteArrayContent(requestBytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        var request = new HttpRequestMessage(HttpMethod.Post, "/chat/completions") { Content = content };
        return await app.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
    }
}
