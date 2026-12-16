using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Ghcp.HostTests;

public sealed class ChatForwardingTests
{
    [Test]
    public async Task NonStreamRootAliasIsByteEqual() =>
        await AssertS1Async("/chat/completions");

    [Test]
    public async Task NonStreamV1AliasIsByteEqual() =>
        await AssertS1Async("/v1/chat/completions");

    [Test]
    public async Task StreamRootAliasIsByteEqual() =>
        await AssertS2Async("/chat/completions");

    [Test]
    public async Task StreamV1AliasIsByteEqual() =>
        await AssertS2Async("/v1/chat/completions");

    [Test]
    public async Task RequestBytesReachTheUpstreamUnchanged()
    {
        string captureDirectory = Path.Combine(Path.GetTempPath(), "ghcp-hosttests-" + Guid.NewGuid().ToString("N"));

        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: captureDirectory);
            byte[] requestBytes = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s1", "request.json"));

            using HttpResponseMessage response = await PostAsync(app.Client, "/chat/completions", requestBytes);

            await Assert.That((int)response.StatusCode).IsEqualTo(200);

            var bodies = new List<string>();

            foreach (string captureFile in Directory.GetFiles(captureDirectory, "*.jsonl"))
            {
                foreach (string line in await File.ReadAllLinesAsync(captureFile))
                {
                    using JsonDocument document = JsonDocument.Parse(line);

                    if (document.RootElement.GetProperty("path").GetString() == "/chat/completions")
                    {
                        bodies.Add(document.RootElement.GetProperty("body").GetString()!);
                    }
                }
            }

            await Assert.That(bodies.Count).IsEqualTo(1);
            await Assert.That(bodies[0]).IsEqualTo(Encoding.UTF8.GetString(requestBytes));
        }
        finally
        {
            if (Directory.Exists(captureDirectory))
            {
                Directory.Delete(captureDirectory, recursive: true);
            }
        }
    }

    private static async Task AssertS1Async(string path)
    {
        await using TestApp app = await HostFixture.StartAsync();
        byte[] requestBytes = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s1", "request.json"));
        byte[] expected = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s1", "response.json"));

        using HttpResponseMessage response = await PostAsync(app.Client, path, requestBytes);
        byte[] actual = await response.Content.ReadAsByteArrayAsync();

        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(response.Content.Headers.ContentType!.MediaType).IsEqualTo("application/json");
        await Assert.That(actual.AsSpan().SequenceEqual(expected)).IsTrue();
    }

    private static async Task AssertS2Async(string path)
    {
        await using TestApp app = await HostFixture.StartAsync();
        byte[] requestBytes = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s2", "request.json"));
        byte[] expected = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s2", "response.sse"));

        using HttpResponseMessage response = await PostAsync(app.Client, path, requestBytes);
        byte[] actual = await response.Content.ReadAsByteArrayAsync();

        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(response.Content.Headers.ContentType!.MediaType).IsEqualTo("text/event-stream");
        await Assert.That(actual.AsSpan().SequenceEqual(expected)).IsTrue();
        await Assert.That(Encoding.UTF8.GetString(actual).EndsWith("data: [DONE]\n\n", StringComparison.Ordinal)).IsTrue();
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, byte[] body)
    {
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
    }
}
