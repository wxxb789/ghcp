using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Kernel.Wire;
using Ghcp.MockUpstream;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class CrossWireParityTests
{
    private sealed class CrossWireParityCapture
    {
        public List<(string Path, string Body, Dictionary<string, string> Headers)> Items { get; } = [];
    }

    private static string FilePath(string relative) =>
        Path.Combine(HostFixture.RepoRoot(), "tests", "Ghcp.HostTests", "Fixtures", "CrossWire", relative);

    internal static async Task RunCaseAsync(
        string group,
        string name,
        Func<OverloadFallbackMap, Func<HttpMessageHandler, HttpMessageHandler>, Task<TestApp>>? start,
        CancellationToken ct)
    {
        string basePath = FilePath(Path.Combine(group, name));
        byte[] requestBody = await File.ReadAllBytesAsync(basePath + ".request.json", ct);
        using JsonDocument metaDocument = JsonDocument.Parse(await File.ReadAllBytesAsync(basePath + ".meta.json", ct));
        JsonElement meta = metaDocument.RootElement;
        var capture = new CrossWireParityCapture();
        var fallbackMap = OverloadFallbackMap.Empty;
        if (meta.TryGetProperty("overloadFallback", out JsonElement fallback))
        {
            fallbackMap = new OverloadFallbackMap([
                new KeyValuePair<string, string>(
                    fallback.GetProperty("source").GetString()!,
                    fallback.GetProperty("target").GetString()!),
            ]);
        }

        Func<HttpMessageHandler, HttpMessageHandler> wrapPrimary = inner =>
            new DelegateHttpHandler(async (outgoing, token) =>
            {
                if (outgoing.RequestUri?.AbsolutePath is string path
                    && path is "/responses" or "/v1/messages" or "/chat/completions")
                {
                    string body = outgoing.Content is null ? string.Empty : await outgoing.Content.ReadAsStringAsync(token);
                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (outgoing.Headers.TryGetValues("x-initiator", out IEnumerable<string>? values))
                    {
                        headers["x-initiator"] = values.Single();
                    }

                    lock (capture)
                    {
                        capture.Items.Add((path, body, headers));
                    }
                }

                using var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
                return await invoker.SendAsync(outgoing, token);
            });

        await using TestApp app = start is null
            ? await HostFixture.StartAsync(
                overloadFallbacks: fallbackMap,
                upstreamQueueMaxRetries: 0,
                wrapPrimary: wrapPrimary)
            : await start(fallbackMap, wrapPrimary);
        if (meta.TryGetProperty("script", out JsonElement script))
        {
            foreach (JsonElement step in script.EnumerateArray())
            {
                app.Control.SetScript(
                    step.GetProperty("path").GetString()!,
                    new MockScriptStep(Status: step.GetProperty("status").GetInt32()));
            }
        }

        string clientPath = meta.GetProperty("clientPath").GetString()!;
        using var content = new ByteArrayContent(requestBody);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        using HttpResponseMessage response = await app.Client.PostAsync(clientPath, content, ct);
        byte[] responseBody = await response.Content.ReadAsByteArrayAsync(ct);
        string media = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
        int status = (int)response.StatusCode;
        string expectedPath = basePath + ".expected.json";

        await Assert.That(File.Exists(expectedPath)).IsTrue().Because(name + ": expected file missing");
        using JsonDocument expectedDocument = JsonDocument.Parse(await File.ReadAllBytesAsync(expectedPath, ct));
        JsonElement expectedRoot = expectedDocument.RootElement;
        await Assert.That(status).IsEqualTo(expectedRoot.GetProperty("status").GetInt32()).Because(name + ": status");
        await Assert.That(media).IsEqualTo(expectedRoot.GetProperty("media").GetString()).Because(name + ": media");
        JsonElement expectedCaptures = expectedRoot.GetProperty("captures");
        await Assert.That(capture.Items.Count).IsEqualTo(expectedCaptures.GetArrayLength()).Because(name + ": capture count");
        for (int index = 0; index < expectedCaptures.GetArrayLength(); index++)
        {
            JsonElement expectedCapture = expectedCaptures[index];
            await Assert.That(capture.Items[index].Path).IsEqualTo(expectedCapture.GetProperty("path").GetString())
                .Because($"{name}: capture {index} path");
            await Assert.That(Canonical(JsonElement.Parse(capture.Items[index].Body)))
                .IsEqualTo(Canonical(expectedCapture.GetProperty("body")))
                .Because($"{name}: capture {index} body");
            foreach (JsonProperty header in expectedCapture.GetProperty("headers").EnumerateObject())
            {
                await Assert.That(capture.Items[index].Headers.TryGetValue(header.Name, out string? actual) ? actual : null)
                    .IsEqualTo(header.Value.GetString()).Because($"{name}: capture {index} header {header.Name}");
            }
        }

        if (media == "text/event-stream")
        {
            string actual = NormalizeSse(Encoding.UTF8.GetString(responseBody));
            string expected = expectedRoot.GetProperty("sse").GetString()!;
            await Assert.That(actual).IsEqualTo(expected).Because(name + ": SSE body");
        }
        else
        {
            string actual = NormalizeJson(Encoding.UTF8.GetString(responseBody));
            await Assert.That(Canonical(JsonElement.Parse(actual)))
                .IsEqualTo(Canonical(expectedRoot.GetProperty("response")))
                .Because(name + ": response body");
        }

        ct.ThrowIfCancellationRequested();
    }

    internal static Task RunCaseAsync(string group, string name, CancellationToken ct) =>
        RunCaseAsync(group, name, start: null, ct);

    internal static string NormalizeJson(string text)
    {
        var counters = new Dictionary<string, int>(StringComparer.Ordinal);
        JsonNode node = JsonNode.Parse(text)!;
        NormalizeNode(node, counters);
        return node.ToJsonString();
    }

    internal static string NormalizeSse(string text)
    {
        var counters = new Dictionary<string, int>(StringComparer.Ordinal);
        var blocks = new List<string>();
        foreach (string block in text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            string? eventName = null;
            string? data = null;
            foreach (string line in block.Split('\n'))
            {
                if (line.StartsWith("event: ", StringComparison.Ordinal))
                {
                    eventName = line["event: ".Length..];
                }

                if (line.StartsWith("data: ", StringComparison.Ordinal))
                {
                    data = line["data: ".Length..];
                }
            }

            if (data is null)
            {
                continue;
            }

            try
            {
                if (data == "[DONE]")
                {
                    blocks.Add((eventName ?? string.Empty) + " " + data);
                    continue;
                }

                JsonNode node = JsonNode.Parse(data)!;
                NormalizeNode(node, counters);
                blocks.Add((eventName ?? string.Empty) + " " + Canonical(JsonElement.Parse(node.ToJsonString())));
            }
            catch (JsonException)
            {
                blocks.Add((eventName ?? string.Empty) + " " + data);
            }
        }

        return string.Join('\n', blocks);
    }

    private static void NormalizeNode(JsonNode node, Dictionary<string, int> counters)
    {
        if (node is JsonObject obj)
        {
            foreach (string name in obj.Select(static property => property.Key).ToList())
            {
                JsonNode? value = obj[name];
                if (name is "created" or "created_at" && value is JsonValue created && created.TryGetValue<long>(out _))
                {
                    obj[name] = 1700000000;
                    continue;
                }

                if (value is JsonValue scalar && scalar.TryGetValue<string>(out string? text) && GeneratedIdPrefix(text) is { } prefix)
                {
                    counters.TryGetValue(prefix, out int next);
                    next++;
                    counters[prefix] = next;
                    obj[name] = $"{prefix}_fixture_{next}";
                }
                else if (value is not null)
                {
                    NormalizeNode(value, counters);
                }
            }

            return;
        }

        if (node is JsonArray array)
        {
            for (int index = 0; index < array.Count; index++)
            {
                JsonNode? value = array[index];
                if (value is JsonValue scalar && scalar.TryGetValue<string>(out string? text) && GeneratedIdPrefix(text) is { } prefix)
                {
                    counters.TryGetValue(prefix, out int next);
                    next++;
                    counters[prefix] = next;
                    array[index] = $"{prefix}_fixture_{next}";
                }
                else if (value is not null)
                {
                    NormalizeNode(value, counters);
                }
            }
        }
    }

    private static string? GeneratedIdPrefix(string text)
    {
        int underscore = text.IndexOf('_');
        if (underscore <= 0 || text.Length - underscore - 1 != 24)
        {
            return null;
        }

        string prefix = text[..underscore];
        if (prefix is not ("resp" or "msg" or "fc" or "ctc" or "rs"))
        {
            return null;
        }

        foreach (char value in text[(underscore + 1)..])
        {
            if (!char.IsAsciiHexDigitLower(value))
            {
                return null;
            }
        }

        return prefix;
    }

    internal static string Canonical(JsonElement element)
    {
        var builder = new StringBuilder();
        Append(element, builder);
        return builder.ToString();

        static void Append(JsonElement node, StringBuilder builder)
        {
            switch (node.ValueKind)
            {
                case JsonValueKind.Object:
                    builder.Append('{');
                    bool first = true;
                    foreach (JsonProperty property in node.EnumerateObject().OrderBy(static item => item.Name, StringComparer.Ordinal))
                    {
                        if (!first)
                        {
                            builder.Append(',');
                        }

                        first = false;
                        builder.Append('"').Append(JsonEncodedText.Encode(property.Name)).Append("\":");
                        Append(property.Value, builder);
                    }

                    builder.Append('}');
                    break;
                case JsonValueKind.Array:
                    builder.Append('[');
                    bool firstItem = true;
                    foreach (JsonElement item in node.EnumerateArray())
                    {
                        if (!firstItem)
                        {
                            builder.Append(',');
                        }

                        firstItem = false;
                        Append(item, builder);
                    }

                    builder.Append(']');
                    break;
                default:
                    builder.Append(node.GetRawText());
                    break;
            }
        }
    }

    [Test, Timeout(10_000)]
    public Task ChatToResponsesMinimal(CancellationToken ct) =>
        RunCaseAsync("Parity", "chat-to-responses-minimal", ct);

    [Test, Timeout(10_000)]
    public Task ChatToResponsesTool(CancellationToken ct) =>
        RunCaseAsync("Parity", "chat-to-responses-tool", ct);

    [Test, Timeout(10_000)]
    public Task ChatToResponsesStream(CancellationToken ct) =>
        RunCaseAsync("Parity", "chat-to-responses-stream", ct);

    [Test, Timeout(10_000)]
    public Task ChatToMessagesMinimal(CancellationToken ct) =>
        RunCaseAsync("Parity", "chat-to-messages-minimal", ct);

    [Test, Timeout(10_000)]
    public Task ChatToMessagesTool(CancellationToken ct) =>
        RunCaseAsync("Parity", "chat-to-messages-tool", ct);

    [Test, Timeout(10_000)]
    public Task ChatToMessagesStream(CancellationToken ct) =>
        RunCaseAsync("Parity", "chat-to-messages-stream", ct);

    [Test, Timeout(10_000)]
    public Task ResponsesToMessagesMinimal(CancellationToken ct) =>
        RunCaseAsync("Parity", "responses-to-messages-minimal", ct);

    [Test, Timeout(10_000)]
    public Task ResponsesToMessagesTool(CancellationToken ct) =>
        RunCaseAsync("Parity", "responses-to-messages-tool", ct);

    [Test, Timeout(10_000)]
    public Task ResponsesToMessagesStream(CancellationToken ct) =>
        RunCaseAsync("Parity", "responses-to-messages-stream", ct);

    [Test, Timeout(10_000)]
    public Task FallbackToSameWireResponsesTargetSucceeds(CancellationToken ct) =>
        RunCaseAsync("Parity", "fallback-same-wire", ct);

    [Test, Timeout(10_000)]
    public Task FallbackToDifferentWireRejected(CancellationToken ct) =>
        RunCaseAsync("Parity", "fallback-different-wire", ct);
}
