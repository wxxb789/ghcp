using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Kernel.Conversation;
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
            if (clientPath == "/chat/completions")
            {
                await AssertChatStreamSchemaAsync(name, responseBody, ct);
            }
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

    internal static async Task AssertTranslatedChatAcceptsResponseFormatsAsync(CancellationToken ct)
    {
        var capturedBodies = new List<string>();
        await using TestApp app = await HostFixture.StartAsync(
            upstreamQueueMaxRetries: 0,
            wrapPrimary: inner => new DelegateHttpHandler(async (outgoing, token) =>
            {
                if (outgoing.RequestUri?.AbsolutePath == "/responses" && outgoing.Content is not null)
                {
                    string captured = await outgoing.Content.ReadAsStringAsync(token);
                    lock (capturedBodies)
                    {
                        capturedBodies.Add(captured);
                    }
                }

                using var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
                return await invoker.SendAsync(outgoing, token);
            }));
        const string prefix =
            """{"model":"mock-responses-only","messages":[{"role":"user","content":"hello"}],"response_format":""";
        foreach ((string format, string expected) in new[]
        {
            ("""{"type":"text"}""", "none"),
            ("""{"type":"json_object"}""", "json_object"),
            ("""{"type":"json_schema","json_schema":{"name":"out","schema":{"type":"object"}}}""", "json_schema"),
        })
        {
            using var content = new ByteArrayContent(Encoding.UTF8.GetBytes(prefix + format + "}"));
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            using HttpResponseMessage response = await app.Client.PostAsync("/chat/completions", content, ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(200).Because("translated Chat " + expected);
            string upstreamBody;
            lock (capturedBodies)
            {
                upstreamBody = capturedBodies[^1];
            }

            using JsonDocument document = JsonDocument.Parse(upstreamBody);
            if (expected == "none")
            {
                await Assert.That(document.RootElement.TryGetProperty("text", out _)).IsFalse()
                    .Because("Chat text response_format maps to default Responses text");
            }
            else
            {
                await Assert.That(document.RootElement.GetProperty("text").GetProperty("format").GetProperty("type").GetString())
                    .IsEqualTo(expected);
            }
        }
    }

    private static async Task AssertChatStreamSchemaAsync(string name, byte[] body, CancellationToken ct)
    {
        var seenOrdinals = new HashSet<int>();
        int nextOrdinal = 0;
        int toolLanes = 0;
        string? finishReason = null;
        var decoder = new CopilotChatSseDecoder();
        var events = new List<ConversationStreamEvent>();
        foreach (string block in Encoding.UTF8.GetString(body).Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            string? data = null;
            foreach (string line in block.Split('\n'))
            {
                if (line.StartsWith("data: ", StringComparison.Ordinal))
                {
                    data = line["data: ".Length..];
                }
            }

            if (data is null)
            {
                continue;
            }

            if (data != "[DONE]")
            {
                using JsonDocument document = JsonDocument.Parse(data);
                JsonElement root = document.RootElement;
                if (root.TryGetProperty("choices", out JsonElement choices) && choices.GetArrayLength() == 1)
                {
                    JsonElement choice = choices[0];
                    await Assert.That(choice.TryGetProperty("tool_calls", out _)).IsFalse()
                        .Because(name + ": streamed tool_calls must be inside delta");
                    await Assert.That(choice.TryGetProperty("delta", out JsonElement delta)).IsTrue()
                        .Because(name + ": chunk must carry delta");
                    if (delta.TryGetProperty("tool_calls", out JsonElement toolCalls))
                    {
                        foreach (JsonElement tool in toolCalls.EnumerateArray())
                        {
                            int index = tool.GetProperty("index").GetInt32();
                            if (seenOrdinals.Add(index))
                            {
                                await Assert.That(index).IsEqualTo(nextOrdinal)
                                    .Because(name + ": tool lanes must be dense 0-based ordinals");
                                nextOrdinal++;
                                toolLanes++;
                                await Assert.That(tool.GetProperty("id").GetString() is { Length: > 0 }).IsTrue();
                                await Assert.That(tool.GetProperty("type").GetString()).IsEqualTo("function");
                                await Assert.That(tool.GetProperty("function").GetProperty("name").GetString() is { Length: > 0 }).IsTrue();
                            }
                        }
                    }

                    if (choice.TryGetProperty("finish_reason", out JsonElement finish) && finish.ValueKind == JsonValueKind.String)
                    {
                        finishReason = finish.GetString();
                    }
                }
            }

            decoder.DecodeFrame(Encoding.UTF8.GetBytes(data), events.Add);
        }

        decoder.Complete(events.Add);
        await Assert.That(events.Any(static item => item.Kind == ConversationStreamEventKind.StreamFailed)).IsFalse()
            .Because(name + ": Chat stream did not decode");
        if (finishReason == "tool_calls")
        {
            await Assert.That(toolLanes).IsGreaterThan(0).Because(name + ": finish tool_calls without tool chunk");
            await Assert.That(events.Any(static item => item.Kind == ConversationStreamEventKind.ToolArgumentsDelta))
                .IsTrue().Because(name + ": decoded Chat stream lost tool arguments");
        }

        ct.ThrowIfCancellationRequested();
    }

    internal static string NormalizeJson(string text)
    {
        var replacements = new Dictionary<string, string>(StringComparer.Ordinal);
        var counters = new Dictionary<string, int>(StringComparer.Ordinal);
        JsonNode node = JsonNode.Parse(text)!;
        NormalizeNode(node, replacements, counters);
        return node.ToJsonString();
    }

    internal static string NormalizeSse(string text)
    {
        var replacements = new Dictionary<string, string>(StringComparer.Ordinal);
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
                NormalizeNode(node, replacements, counters);
                blocks.Add((eventName ?? string.Empty) + " " + Canonical(JsonElement.Parse(node.ToJsonString())));
            }
            catch (JsonException)
            {
                blocks.Add((eventName ?? string.Empty) + " " + data);
            }
        }

        return string.Join('\n', blocks);
    }

    private static void NormalizeNode(
        JsonNode node,
        Dictionary<string, string> replacements,
        Dictionary<string, int> counters)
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
                    obj[name] = NormalizeGeneratedId(text, prefix, replacements, counters);
                }
                else if (value is not null)
                {
                    NormalizeNode(value, replacements, counters);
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
                    array[index] = NormalizeGeneratedId(text, prefix, replacements, counters);
                }
                else if (value is not null)
                {
                    NormalizeNode(value, replacements, counters);
                }
            }
        }
    }

    private static string NormalizeGeneratedId(
        string raw,
        string prefix,
        Dictionary<string, string> replacements,
        Dictionary<string, int> counters)
    {
        if (replacements.TryGetValue(raw, out string? existing))
        {
            return existing;
        }

        counters.TryGetValue(prefix, out int next);
        next++;
        counters[prefix] = next;
        string placeholder = $"{prefix}_fixture_{next}";
        replacements[raw] = placeholder;
        return placeholder;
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
    public async Task ChatToResponsesMinimal(CancellationToken ct)
    {
        await RunCaseAsync("Parity", "chat-to-responses-minimal", ct);
        await AssertTranslatedChatAcceptsResponseFormatsAsync(ct);
    }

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
    public async Task FallbackToDifferentWireSucceeds(CancellationToken ct)
    {
        var capture = new CrossWireParityCapture();
        byte[] requestBody = await File.ReadAllBytesAsync(
            FilePath(Path.Combine("Parity", "fallback-different-wire")) + ".request.json",
            ct);
        Func<HttpMessageHandler, HttpMessageHandler> wrapPrimary = inner =>
            new DelegateHttpHandler(async (outgoing, token) =>
            {
                if (outgoing.RequestUri?.AbsolutePath is string path && path is "/responses" or "/chat/completions")
                {
                    string body = outgoing.Content is null ? string.Empty : await outgoing.Content.ReadAsStringAsync(token);
                    lock (capture)
                    {
                        capture.Items.Add((path, body, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)));
                    }
                }

                using var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
                return await invoker.SendAsync(outgoing, token);
            });
        var fallbackMap = new OverloadFallbackMap([
            new KeyValuePair<string, string>("mock-responses-only", "mock-chat-responses"),
        ]);
        await using TestApp app = await HostFixture.StartAsync(
            overloadFallbacks: fallbackMap,
            upstreamQueueMaxRetries: 0,
            wrapPrimary: wrapPrimary);
        app.Control.SetScript(MockEndpointMap.ResponsesPath, new MockScriptStep(Status: 529));
        using var content = new ByteArrayContent(requestBody);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        using HttpResponseMessage response = await app.Client.PostAsync("/chat/completions", content, ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        using JsonDocument responseDocument = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        await Assert.That(responseDocument.RootElement.GetProperty("model").GetString())
            .IsEqualTo("mock-chat-responses");
        await Assert.That(capture.Items.Count).IsEqualTo(2);
        await Assert.That(capture.Items[0].Path).IsEqualTo("/responses");
        using JsonDocument first = JsonDocument.Parse(capture.Items[0].Body);
        await Assert.That(first.RootElement.GetProperty("model").GetString()).IsEqualTo("mock-responses-only");
        await Assert.That(capture.Items[1].Path).IsEqualTo("/chat/completions");
        using JsonDocument second = JsonDocument.Parse(capture.Items[1].Body);
        await Assert.That(second.RootElement.GetProperty("model").GetString()).IsEqualTo("mock-chat-responses");
    }
}
