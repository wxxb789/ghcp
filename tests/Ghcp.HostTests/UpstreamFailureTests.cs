using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Ghcp.HostTests;

public sealed class UpstreamFailureTests
{
    private static readonly byte[] MockErrorBody =
        Encoding.UTF8.GetBytes("""{"error":{"message":"mock upstream error","type":"upstream_error"}}""");

    [Test]
    public async Task Upstream500KeepsStatusAndBody()
    {
        await using TestApp app = await HostFixture.StartAsync(errorStatus: 500);
        using HttpResponseMessage response = await PostS1Async(app);
        byte[] body = await response.Content.ReadAsByteArrayAsync();

        await Assert.That((int)response.StatusCode).IsEqualTo(500);
        await Assert.That(body.AsSpan().SequenceEqual(MockErrorBody)).IsTrue();
    }

    [Test]
    public async Task Upstream429KeepsStatusAndBody()
    {
        await using TestApp app = await HostFixture.StartAsync(errorStatus: 429);
        using HttpResponseMessage response = await PostS1Async(app);
        byte[] body = await response.Content.ReadAsByteArrayAsync();

        await Assert.That((int)response.StatusCode).IsEqualTo(429);
        await Assert.That(body.AsSpan().SequenceEqual(MockErrorBody)).IsTrue();
    }

    [Test]
    public async Task RefusedUpstreamConnectionBecomesInternalError()
    {
        await using TestApp app = await HostFixture.StartAsync(refuseChat: true);
        using HttpResponseMessage response = await PostS1Async(app);
        string body = await response.Content.ReadAsStringAsync();

        await Assert.That((int)response.StatusCode).IsEqualTo(500);

        using JsonDocument document = JsonDocument.Parse(body);
        JsonElement error = document.RootElement.GetProperty("error");

        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("error");
        await Assert.That(error.GetProperty("message").GetString()!.Contains("Connection refused", StringComparison.Ordinal)).IsTrue();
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
