using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Ghcp.MockUpstream;

namespace Ghcp.HostTests;

public sealed class AnthropicToChatResponseReplayTests
{
    private static string FixtureDirectory()
    {
        return Path.Combine(HostFixture.RepoRoot(), "tests", "Ghcp.CodecTests", "Fixtures", "AnthropicToChat", "response");
    }

    public static IEnumerable<string> NonSuccessNames()
    {
        foreach (string path in Directory.EnumerateFiles(FixtureDirectory(), "*.meta.json").Order(StringComparer.Ordinal))
        {
            using JsonDocument metadata = JsonDocument.Parse(File.ReadAllBytes(path));
            if (metadata.RootElement.GetProperty("upstreamStatus").GetInt32() is < 200 or >= 300)
            {
                yield return Path.GetFileName(path)[..^".meta.json".Length];
            }
        }
    }

    [Test, MethodDataSource(nameof(NonSuccessNames)), Timeout(10_000)]
    public async Task NonSuccessUpstreamFixtureMatchesTheClientErrorResponse(string name, CancellationToken ct)
    {
        string directory = FixtureDirectory();
        using JsonDocument metadataDocument = JsonDocument.Parse(
            await File.ReadAllBytesAsync(Path.Combine(directory, name + ".meta.json"), ct));
        JsonElement metadata = metadataDocument.RootElement;
        int upstreamStatus = metadata.GetProperty("upstreamStatus").GetInt32();
        int expectedStatus = metadata.GetProperty("expectedStatus").GetInt32();
        bool requestStream = metadata.GetProperty("requestStream").GetBoolean();
        string upstreamContentType = metadata.GetProperty("upstreamContentType").GetString()!;
        string expectedContentType = metadata.GetProperty("contentType").GetString()!;
        byte[] upstream = await File.ReadAllBytesAsync(Path.Combine(directory, name + ".upstream.json"), ct);
        string expected = await File.ReadAllTextAsync(Path.Combine(directory, name + ".client.json"), ct);
        int calls = 0;

        await using TestApp app = await HostFixture.StartAsync(wrapPrimary: inner =>
        {
            var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
            return new DelegateHttpHandler(async (message, token) =>
            {
                if (message.RequestUri?.AbsolutePath == MockEndpointMap.ChatPath)
                {
                    Interlocked.Increment(ref calls);
                    var response = new HttpResponseMessage((HttpStatusCode)upstreamStatus)
                    {
                        Content = new ByteArrayContent(upstream),
                    };
                    response.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(upstreamContentType);
                    return response;
                }

                return await invoker.SendAsync(message, token);
            });
        });

        string body =
            """{"model":"claude-sonnet-5","max_tokens":32,"messages":[{"role":"user","content":"hello"}]"""
            + (requestStream ? ""","stream":true}""" : """}""");
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await app.Client.PostAsync("/v1/messages", content, ct);
        string actual = await response.Content.ReadAsStringAsync(ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(expectedStatus).Because(actual);
        await Assert.That(calls).IsEqualTo(1).Because(name);
        await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo(expectedContentType).Because(name);
        using JsonDocument actualDocument = JsonDocument.Parse(actual);
        using JsonDocument expectedDocument = JsonDocument.Parse(expected);
        await Assert.That(JsonElement.DeepEquals(actualDocument.RootElement, expectedDocument.RootElement)).IsTrue()
            .Because($"{name}: actual {actual} expected {expected}");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
