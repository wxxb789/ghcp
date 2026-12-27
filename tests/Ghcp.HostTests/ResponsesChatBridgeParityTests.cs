using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Kernel.Wire;
using Ghcp.MockUpstream;
using static Ghcp.HostTests.RecoveryRouteProbe;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class ResponsesChatBridgeParityTests
{
    private const string ToolUpstream =
        """{"id":"chatcmpl-tool","object":"chat.completion","created":1765939200,"model":"host-chat-tool","choices":[{"index":0,"message":{"role":"assistant","content":null,"tool_calls":[{"id":"call_1","type":"function","function":{"name":"lookup","arguments":"{\"query\":\"q\"}"}}]},"finish_reason":"tool_calls"}],"usage":{"prompt_tokens":10,"completion_tokens":5,"total_tokens":15}}""";

    private const string ToolModels =
        """{"data":[{"id":"host-chat-tool","supported_endpoints":["/chat/completions"],"capabilities":{"supports":{"tool_calls":true,"parallel_tool_calls":true,"streaming":true,"vision":true,"structured_outputs":true,"reasoning_effort":["low","medium","high"]},"limits":{"max_output_tokens":32000}}}]}""";

    private const string ErrorFrameWire =
        "data: {\"type\":\"error\",\"error\":{\"message\":\"Boom from upstream.\"}}\n\n";

    private static readonly string[] HeaderNames = ["x-initiator", "x-interaction-type", "copilot-vision-request"];

    private sealed class UpstreamCapture
    {
        public List<string> Bodies { get; } = [];

        public List<string> Paths { get; } = [];

        public List<Dictionary<string, string>> Headers { get; } = [];
    }

    private static async Task<TestApp> StartAsync(
        UpstreamCapture capture,
        bool fallback = true,
        string? modelsBody = null,
        TimeProvider? timeProvider = null,
        double? jitter = null,
        int upstreamQueueMaxRetries = 1,
        OverloadFallbackMap? overloadFallbacks = null)
    {
        return await HostFixture.StartAsync(
            modelsBody: modelsBody,
            responsesChatCompletionsFallback: fallback,
            timeProvider: timeProvider,
            jitter: jitter is { } value ? () => value : null,
            upstreamQueueMaxRetries: upstreamQueueMaxRetries,
            overloadFallbacks: overloadFallbacks,
            wrapPrimary: inner => new DelegateHttpHandler(async (outgoing, token) =>
            {
                if (outgoing.RequestUri?.AbsolutePath is string path
                    && path is MockEndpointMap.ChatPath or MockEndpointMap.ResponsesPath)
                {
                    string body = await outgoing.Content!.ReadAsStringAsync(token);
                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (string name in HeaderNames)
                    {
                        if (outgoing.Headers.TryGetValues(name, out IEnumerable<string>? values))
                        {
                            headers[name] = values.Single();
                        }
                    }

                    lock (capture)
                    {
                        capture.Bodies.Add(body);
                        capture.Paths.Add(path);
                        capture.Headers.Add(headers);
                    }
                }

                using var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
                return await invoker.SendAsync(outgoing, token);
            }));
    }

    private static async Task<(HttpStatusCode Status, byte[] Body, string? Media, HttpResponseMessage Raw)> PostAsync(
        TestApp app,
        string path,
        string body,
        CancellationToken ct)
    {
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        HttpResponseMessage response = await app.Client.PostAsync(path, content, ct);
        byte[] bytes = await response.Content.ReadAsByteArrayAsync(ct);
        return (response.StatusCode, bytes, response.Content.Headers.ContentType?.MediaType, response);
    }

    private static string Fixture(string file) =>
        Path.Combine(HostFixture.RepoRoot(), "tests", "Ghcp.HostTests", "Fixtures", "ResponsesChatBridge", file);

    private static string Canonical(JsonElement element)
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
                        if (!first) builder.Append(',');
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
                        if (!firstItem) builder.Append(',');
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

    private static string NormalizeJson(string text)
    {
        var counters = new Dictionary<string, int>(StringComparer.Ordinal);
        JsonNode node = JsonNode.Parse(text)!;
        NormalizeNode(node, counters);
        return node.ToJsonString();
    }

    private static string NormalizeSse(string text)
    {
        var counters = new Dictionary<string, int>(StringComparer.Ordinal);
        var blocks = new List<string>();
        foreach (string block in text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            string? eventName = null;
            string? data = null;
            foreach (string line in block.Split('\n'))
            {
                if (line.StartsWith("event: ", StringComparison.Ordinal)) eventName = line["event: ".Length..];
                if (line.StartsWith("data: ", StringComparison.Ordinal)) data = line["data: ".Length..];
            }

            if (data is null) continue;
            try
            {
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
                if (name == "created_at" && value is JsonValue created && created.TryGetValue<long>(out _))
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
        if (underscore <= 0 || text.Length - underscore - 1 != 24) return null;
        string prefix = text[..underscore];
        if (prefix is not ("resp" or "msg" or "fc" or "ctc")) return null;
        foreach (char value in text[(underscore + 1)..])
        {
            if (!char.IsAsciiHexDigitLower(value)) return null;
        }

        return prefix;
    }

    private static async Task AssertJsonAsync(byte[] actual, string expectedPath)
    {
        string expected = NormalizeJson(await File.ReadAllTextAsync(expectedPath));
        string normalized = NormalizeJson(Encoding.UTF8.GetString(actual));
        await Assert.That(Canonical(JsonElement.Parse(normalized))).IsEqualTo(Canonical(JsonElement.Parse(expected)));
    }

    [Test, Timeout(10_000)]
    public async Task MinimalBridgeAnswersWithResponsesAndCapturedChatBody(CancellationToken ct)
    {
        var capture = new UpstreamCapture();
        await using TestApp app = await StartAsync(capture);
        string request = await File.ReadAllTextAsync(Fixture("minimal.request.json"), ct);
        (HttpStatusCode status, byte[] body, string? media, HttpResponseMessage raw) = await PostAsync(app, "/responses", request, ct);
        using (raw)
        {
            await Assert.That(status).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(media).IsEqualTo("application/json");
            await AssertJsonAsync(body, Fixture("minimal.expected.json"));
            await Assert.That(capture.Bodies.Count).IsEqualTo(1);
            string expectedChat = await File.ReadAllTextAsync(Fixture("minimal.out.chat.json"), ct);
            await Assert.That(Canonical(JsonElement.Parse(capture.Bodies[0])))
                .IsEqualTo(Canonical(JsonElement.Parse(expectedChat)));
            await Assert.That(capture.Headers[0]["x-initiator"]).IsEqualTo("user");
        }
    }

    [Test, Timeout(10_000)]
    public async Task ToolBridgeAnswersWithResponsesAndCapturedChatBody(CancellationToken ct)
    {
        var capture = new UpstreamCapture();
        await using TestApp app = await StartAsync(capture, modelsBody: ToolModels);
        app.Control.SetScript(MockEndpointMap.ChatPath, new MockScriptStep(Body: ToolUpstream));
        string request = await File.ReadAllTextAsync(Fixture("tool.request.json"), ct);
        (HttpStatusCode status, byte[] body, _, HttpResponseMessage raw) = await PostAsync(app, "/responses", request, ct);
        using (raw)
        {
            await Assert.That(status).IsEqualTo(HttpStatusCode.OK);
            await AssertJsonAsync(body, Fixture("tool.expected.json"));
            await Assert.That(capture.Bodies.Count).IsEqualTo(1);
            string expectedChat = await File.ReadAllTextAsync(Fixture("tool.out.chat.json"), ct);
            await Assert.That(Canonical(JsonElement.Parse(capture.Bodies[0])))
                .IsEqualTo(Canonical(JsonElement.Parse(expectedChat)));
        }
    }

    [Test, Timeout(10_000)]
    public async Task StreamBridgeAnswersWithResponsesEvents(CancellationToken ct)
    {
        var capture = new UpstreamCapture();
        await using TestApp app = await StartAsync(capture);
        string request = await File.ReadAllTextAsync(Fixture("stream.request.json"), ct);
        (HttpStatusCode status, byte[] body, string? media, HttpResponseMessage raw) = await PostAsync(app, "/responses", request, ct);
        using (raw)
        {
            await Assert.That(status).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(media).IsEqualTo("text/event-stream");
            string actual = NormalizeSse(Encoding.UTF8.GetString(body));
            string expected = NormalizeSse(await File.ReadAllTextAsync(Fixture("stream.expected.sse"), ct));
            await Assert.That(actual).IsEqualTo(expected);
            await Assert.That(capture.Bodies.Count).IsEqualTo(1);
            string expectedChat = await File.ReadAllTextAsync(Fixture("stream.out.chat.json"), ct);
            await Assert.That(Canonical(JsonElement.Parse(capture.Bodies[0])))
                .IsEqualTo(Canonical(JsonElement.Parse(expectedChat)));
        }
    }

    [Test, Timeout(10_000)]
    public async Task StoreAbsentReturns400WithStoreParamAndNoCapture(CancellationToken ct)
    {
        var capture = new UpstreamCapture();
        await using TestApp app = await StartAsync(capture);
        string request = await File.ReadAllTextAsync(Fixture("store-absent.request.json"), ct);
        (HttpStatusCode status, byte[] body, _, HttpResponseMessage raw) = await PostAsync(app, "/responses", request, ct);
        using (raw)
        {
            await Assert.That(status).IsEqualTo(HttpStatusCode.BadRequest);
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement error = document.RootElement.GetProperty("error");
            await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("invalid_request_error");
            await Assert.That(error.GetProperty("param").GetString()).IsEqualTo("store");
            await Assert.That(error.GetProperty("code").GetString()).IsEqualTo("unsupported_responses_state");
            await Assert.That(capture.Bodies.Count).IsEqualTo(0);
        }
    }

    [Test, Timeout(10_000)]
    public async Task StoreTrueReturns400WithStoreParamAndNoCapture(CancellationToken ct)
    {
        var capture = new UpstreamCapture();
        await using TestApp app = await StartAsync(capture);
        string request = await File.ReadAllTextAsync(Fixture("store-true.request.json"), ct);
        (HttpStatusCode status, byte[] body, _, HttpResponseMessage raw) = await PostAsync(app, "/responses", request, ct);
        using (raw)
        {
            await Assert.That(status).IsEqualTo(HttpStatusCode.BadRequest);
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement error = document.RootElement.GetProperty("error");
            await Assert.That(error.GetProperty("param").GetString()).IsEqualTo("store");
            await Assert.That(error.GetProperty("code").GetString()).IsEqualTo("unsupported_responses_state");
            await Assert.That(capture.Bodies.Count).IsEqualTo(0);
        }
    }

    [Test, Timeout(10_000)]
    public async Task FlagOffRejectsChatOnlyModelWithNoCapture(CancellationToken ct)
    {
        var capture = new UpstreamCapture();
        await using TestApp app = await StartAsync(capture, fallback: false);
        string request = await File.ReadAllTextAsync(Fixture("flag-off.request.json"), ct);
        (HttpStatusCode status, byte[] body, _, HttpResponseMessage raw) = await PostAsync(app, "/responses", request, ct);
        using (raw)
        {
            await Assert.That(status).IsEqualTo(HttpStatusCode.BadRequest);
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement error = document.RootElement.GetProperty("error");
            await Assert.That(error.GetProperty("param").GetString()).IsEqualTo("model");
            await Assert.That(error.GetProperty("message").GetString())
                .IsEqualTo("The selected model does not support the responses endpoint.");
            await Assert.That(capture.Bodies.Count).IsEqualTo(0);
        }
    }

    [Test, Timeout(10_000)]
    public async Task InputTokensKeepsResourcePassthroughWithFlagOn(CancellationToken ct)
    {
        var capture = new UpstreamCapture();
        await using TestApp app = await StartAsync(capture);
        const string request =
            """{"model":"claude-haiku-4.5","store":false,"input":[{"type":"message","role":"user","content":"hello"}],"stream":false}""";
        (HttpStatusCode status, byte[] body, _, HttpResponseMessage raw) =
            await PostAsync(app, "/v1/responses/input_tokens", request, ct);
        using (raw)
        {
            // The bridge is create-only: input_tokens keeps its resource passthrough and never
            // dispatches the Chat wire.
            await Assert.That(status).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(capture.Bodies.Count).IsEqualTo(0);
            using JsonDocument document = JsonDocument.Parse(body);
            await Assert.That(document.RootElement.GetProperty("object").GetString())
                .IsEqualTo("response.input_tokens");
        }
    }

    [Test, Timeout(10_000)]
    public async Task UpstreamErrorFrameBecomesErrorAndFailedFrames(CancellationToken ct)
    {
        var capture = new UpstreamCapture();
        await using TestApp app = await StartAsync(capture);
        app.Control.SetScript(MockEndpointMap.ChatPath,
            new MockScriptStep(Headers: Headers("Content-Type", "text/event-stream"), Body: ErrorFrameWire));
        string request = await File.ReadAllTextAsync(Fixture("upstream-error.request.json"), ct);
        (HttpStatusCode status, byte[] body, string? media, HttpResponseMessage raw) = await PostAsync(app, "/responses", request, ct);
        using (raw)
        {
            await Assert.That(status).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(media).IsEqualTo("text/event-stream");
            string actual = NormalizeSse(Encoding.UTF8.GetString(body));
            string expected = NormalizeSse(await File.ReadAllTextAsync(Fixture("upstream-error.expected.sse"), ct));
            await Assert.That(actual).IsEqualTo(expected);
            string[] names = actual.Split('\n').Select(static line => line.Split(' ')[0]).ToArray();
            await Assert.That(names.Contains("error")).IsTrue();
            int errorIndex = Array.IndexOf(names, "error");
            await Assert.That(names[errorIndex + 1]).IsEqualTo("response.failed");
            await Assert.That(names.Length).IsEqualTo(errorIndex + 2);
        }
    }

    [Test, Timeout(10_000)]
    public async Task MalformedUpstreamJsonReturns500RuntimeError(CancellationToken ct)
    {
        var capture = new UpstreamCapture();
        await using TestApp app = await StartAsync(capture);
        app.Control.SetScript(MockEndpointMap.ChatPath,
            new MockScriptStep(Headers: Headers("Content-Type", "application/json"), Body: "{not json"));
        string request = await File.ReadAllTextAsync(Fixture("malformed-json.request.json"), ct);
        (HttpStatusCode status, byte[] body, string? media, HttpResponseMessage raw) = await PostAsync(app, "/responses", request, ct);
        using (raw)
        {
            await Assert.That(status).IsEqualTo(HttpStatusCode.InternalServerError);
            await Assert.That(media).IsEqualTo("application/json");
            await AssertJsonAsync(body, Fixture("malformed-json.expected.json"));
        }
    }

    [Test, Timeout(10_000)]
    public async Task BridgeStreamClientAbortCancelsUpstreamWithoutSynthesizedFrames(CancellationToken ct)
    {
        var capture = new UpstreamCapture();
        await using TestApp app = await StartAsync(capture);
        MockScriptGate gate = app.Control.ScriptGate("bridge-abort");
        app.Control.SetScript(MockEndpointMap.ChatPath,
            new MockScriptStep(
                Headers: Headers("Content-Type", "text/event-stream"),
                Body: "data: {\"id\":\"chatcmpl-fixture\",\"object\":\"chat.completion.chunk\",\"created\":1700000000,\"model\":\"gpt-4.1\",\"choices\":[{\"index\":0,\"delta\":{\"role\":\"assistant\",\"content\":\"Hel\"},\"finish_reason\":null}]}\n\n",
                Gate: "bridge-abort"));
        string request = await File.ReadAllTextAsync(Fixture("stream.request.json"), ct);
        using var clientAbort = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var content = new StringContent(request, Encoding.UTF8, "application/json");
        using var message = new HttpRequestMessage(HttpMethod.Post, "/responses") { Content = content };
        Task<HttpResponseMessage> pending = app.Client.SendAsync(
            message, HttpCompletionOption.ResponseHeadersRead, clientAbort.Token);
        await gate.Entered.WaitAsync(ct);
        await clientAbort.CancelAsync();
        await gate.Cancelled.WaitAsync(ct);
        try
        {
            using HttpResponseMessage response = await pending.WaitAsync(ct);
            string text = Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(ct));
            await Assert.That(text.Contains("response.failed", StringComparison.Ordinal)).IsFalse();
            await Assert.That(text.Contains("\"type\":\"error\"", StringComparison.Ordinal)).IsFalse();
        }
        catch (OperationCanceledException)
        {
            // The client disconnected before any response frame was synthesized.
        }
        catch (IOException)
        {
            // TestServer surfaces the aborted response pipe; no frame was synthesized.
        }
        catch (HttpRequestException)
        {
            // TestServer wraps the aborted response pipe; no frame was synthesized.
        }
        await Assert.That(capture.Bodies.Count).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task BridgeFallbackToSameWireChatTargetSucceeds(CancellationToken ct)
    {
        var capture = new UpstreamCapture();
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await StartAsync(
            capture,
            timeProvider: clock,
            jitter: 0,
            upstreamQueueMaxRetries: 0,
            overloadFallbacks: Fallback("claude-sonnet-5", "claude-haiku-4.5"));
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(retryAfter: null), new MockScriptStep(Body: await S1Async(ct)));
        const string request = """{"model":"claude-sonnet-5","store":false,"input":[{"type":"message","role":"user","content":"hello"}],"stream":false}""";
        Task<HttpResponseMessage> pending = PostRaw(app, request, ct);
        using HttpResponseMessage response = await pending.WaitAsync(ct);
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(capture.Bodies.Count).IsEqualTo(2);
        using JsonDocument first = JsonDocument.Parse(capture.Bodies[0]);
        using JsonDocument second = JsonDocument.Parse(capture.Bodies[1]);
        await Assert.That(first.RootElement.GetProperty("model").GetString()).IsEqualTo("claude-sonnet-5");
        await Assert.That(second.RootElement.GetProperty("model").GetString()).IsEqualTo("claude-haiku-4.5");
    }

    [Test, Timeout(10_000)]
    public async Task BridgeFallbackToDifferentWireSucceeds(CancellationToken ct)
    {
        var capture = new UpstreamCapture();
        await using TestApp app = await StartAsync(
            capture,
            jitter: 0,
            upstreamQueueMaxRetries: 0,
            overloadFallbacks: Fallback("claude-sonnet-5", "mock-chat-responses"));
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(retryAfter: "7"));
        app.Control.SetScript(
            MockEndpointMap.ResponsesPath,
            new MockScriptStep(Body: """{"id":"resp_fallback","object":"response","status":"completed","model":"stale","output":[]}"""));
        const string request = """{"model":"claude-sonnet-5","store":false,"input":[{"type":"message","role":"user","content":"hello"}],"stream":false}""";
        using HttpResponseMessage response = await PostRaw(app, request, ct);
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        await Assert.That(document.RootElement.GetProperty("model").GetString()).IsEqualTo("mock-chat-responses");
        await Assert.That(capture.Paths.SequenceEqual([MockEndpointMap.ChatPath, MockEndpointMap.ResponsesPath])).IsTrue();
        await Assert.That(capture.Bodies.Count).IsEqualTo(2);
        using JsonDocument first = JsonDocument.Parse(capture.Bodies[0]);
        await Assert.That(first.RootElement.GetProperty("model").GetString()).IsEqualTo("claude-sonnet-5");
        using JsonDocument second = JsonDocument.Parse(capture.Bodies[1]);
        await Assert.That(second.RootElement.GetProperty("model").GetString()).IsEqualTo("mock-chat-responses");
        await Assert.That(second.RootElement.GetProperty("store").GetBoolean()).IsFalse();
    }

    private static async Task<HttpResponseMessage> PostRaw(TestApp app, string body, CancellationToken ct)
    {
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        return await app.Client.PostAsync("/responses", content, ct);
    }

    private static async Task<string> S1Async(CancellationToken ct) =>
        await File.ReadAllTextAsync(Path.Combine(HostFixture.ScenariosDirectory(), "s1", "response.json"), ct);
}
