using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Kernel.Wire;
using Ghcp.MockUpstream;
using static Ghcp.HostTests.RecoveryRouteProbe;

namespace Ghcp.HostTests;

/// <summary>
/// The translated Messages -&gt; Responses cell at route level: selection against the scenario's own
/// request and oracle body, the Anthropic envelope for both modes, the four pre-dispatch rejections,
/// the guard's error frame and the same-wire overload fallback.
/// </summary>
[Timeout(10_000)]
public sealed class MessagesResponsesParityTests
{
    private const string ResponsesBody =
        """{"id":"resp-parity","object":"response","status":"completed","model":"served","output":[{"type":"message","content":[{"type":"output_text","text":"answer"}]}],"usage":{"input_tokens":12,"output_tokens":3,"input_tokens_details":{"cached_tokens":2}}}""";

    private const string ChatBody =
        """{"id":"chatcmpl-fallback","object":"chat.completion","created":1765939200,"model":"served","choices":[{"index":0,"message":{"role":"assistant","content":"answer"},"finish_reason":"stop"}],"usage":{"prompt_tokens":12,"completion_tokens":3,"total_tokens":15}}""";

    // 21 structural spaces: the guard's limit is 20, so the first delta trips it.
    private const string GuardStream = """
        event: response.created
        data: {"type":"response.created","sequence_number":0,"response":{"id":"resp-parity","model":"served","status":"in_progress","output":[]}}

        event: response.output_item.added
        data: {"type":"response.output_item.added","output_index":0,"item":{"type":"function_call","call_id":"call-1","name":"lookup","arguments":""}}

        event: response.function_call_arguments.delta
        data: {"type":"response.function_call_arguments.delta","item_id":"fc-1","output_index":0,"delta":"                     "}

        event: response.function_call_arguments.done
        data: {"type":"response.function_call_arguments.done","item_id":"fc-1","output_index":0,"arguments":"{\"q\":1}"}

        event: response.completed
        data: {"type":"response.completed","sequence_number":2,"response":{"id":"resp-parity","model":"served","status":"completed","output":[]}}

        """;

    private const string GuardMessage =
        "Received function call arguments delta containing more than 20 consecutive whitespace characters "
        + "outside a JSON string, or more than 256 inside one.";

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Sse(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "text/event-stream"),
    };

    private static StringContent Messages(string body) => new(body, Encoding.UTF8, "application/json");

    private static string Scenario(string file) =>
        Path.Combine(HostFixture.RepoRoot(), "bench", "scenarios", "s6", file);

    private static string Model(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("model").GetString()!;
    }

    // The fixture catalog: the model advertises reasoning efforts, which is what op 9 filters on.
    private const string ModelsBody = """
        {"data":[{"id":"mock-responses-only","supported_endpoints":["/responses"],"capabilities":{"supports":{"reasoning_effort":["low","medium","high"]},"limits":{}}}]}
        """;

    private static string Request(
        string extraObjectJson = "",
        bool stream = false,
        string messages = """[{"role":"user","content":"hi"}]""")
    {
        string body =
            $$"""{"model":"mock-responses-only","max_tokens":64,"stream":{{(stream ? "true" : "false")}},"messages":{{messages}}}""";
        JsonObject node = JsonNode.Parse(body)!.AsObject();
        if (extraObjectJson.Length > 0)
        {
            foreach (KeyValuePair<string, JsonNode?> pair in JsonNode.Parse(extraObjectJson)!.AsObject())
            {
                node[pair.Key] = pair.Value?.DeepClone();
            }
        }

        return node.ToJsonString();
    }

    private static string ToolAdditionRequest() =>
        """{"model":"mock-responses-only","max_tokens":64,"messages":[{"role":"system","content":[{"type":"tool_addition","tool":{"type":"custom","name":"lookup"},"definition":{"name":"lookup","description":"fixture lookup","input_schema":{"type":"object"}}}]},{"role":"user","content":"hi"}]}""";

    /// <summary>Key-order-insensitive canonical text, so the oracle and the captured body compare.</summary>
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
                    foreach (JsonProperty property in node.EnumerateObject()
                                 .OrderBy(static item => item.Name, StringComparer.Ordinal))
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

    private static async Task<(int Calls, List<string> Bodies, string? Initiator, int Status, byte[] Client, string? Media)>
        PostAsync(
            string request,
            Func<string, HttpResponseMessage> upstream,
            CancellationToken ct,
            OverloadFallbackMap? overloadFallbacks = null,
            string? modelsBody = null)
    {
        var bodies = new List<string>();
        string? initiator = null;
        await using TestApp app = await HostFixture.StartAsync(
            modelsBody: modelsBody,
            overloadFallbacks: overloadFallbacks,
            wrapPrimary: inner => new DelegateHttpHandler(async (outgoing, token) =>
            {
                if (outgoing.RequestUri?.AbsolutePath == MockEndpointMap.ResponsesPath)
                {
                    string body = await outgoing.Content!.ReadAsStringAsync(token);
                    lock (bodies)
                    {
                        bodies.Add(body);
                    }

                    initiator = outgoing.Headers.TryGetValues("X-Initiator", out IEnumerable<string>? values)
                        ? values.Single()
                        : null;
                    return upstream(body);
                }

                using var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
                return await invoker.SendAsync(outgoing, token);
            }));

        using HttpResponseMessage response = await app.Client.PostAsync("/v1/messages", Messages(request), ct);
        byte[] client = await response.Content.ReadAsByteArrayAsync(ct);
        return (bodies.Count, bodies, initiator, (int)response.StatusCode, client,
            response.Content.Headers.ContentType?.MediaType);
    }

    [Test, Timeout(10_000)]
    public async Task SelectionDispatchesToResponses(CancellationToken ct)
    {
        string request = await File.ReadAllTextAsync(Scenario("request.json"), ct);
        string oracle = await File.ReadAllTextAsync(Scenario("upstream.responses.json"), ct);
        string wire = await File.ReadAllTextAsync(Scenario("response.sse"), ct);
        byte[] expectedClient = await File.ReadAllBytesAsync(Scenario("client.messages.sse"), ct);
        (int calls, List<string> bodies, string? initiator, int status, byte[] client, _) =
            await PostAsync(request, _ => Sse(wire), ct, modelsBody: ModelsBody);
        await Assert.That(calls).IsEqualTo(1);
        await Assert.That(status).IsEqualTo(200);
        await Assert.That(initiator).IsEqualTo("agent").Because("the scenario's last turn is the assistant's");

        using JsonDocument captured = JsonDocument.Parse(bodies[0]);
        using JsonDocument expected = JsonDocument.Parse(oracle);
        await Assert.That(Canonical(captured.RootElement)).IsEqualTo(Canonical(expected.RootElement))
            .Because("the captured body must equal the scenario's oracle body");
        // The scenario is a streaming one: the client body must be the scenario's own event list.
        await Assert.That(client.AsSpan().SequenceEqual(expectedClient)).IsTrue();


        (int userCalls, List<string> _, string? userInitiator, int userStatus, byte[] userClient, _) =
            await PostAsync(Request(), _ => Json(ResponsesBody), ct, modelsBody: ModelsBody);
        await Assert.That(userCalls).IsEqualTo(1);
        await Assert.That(userStatus).IsEqualTo(200);
        await Assert.That(userInitiator).IsEqualTo("user").Because("a user-only conversation");
        using JsonDocument envelope = JsonDocument.Parse(userClient);
        await Assert.That(envelope.RootElement.GetProperty("id").GetString()).IsEqualTo("resp-parity");
    }

    [Test, Timeout(10_000)]
    public async Task NonStreamAnswersWithTheAnthropicEnvelope(CancellationToken ct)
    {
        (int _, List<string> _, string? _, int status, byte[] client, string? media) =
            await PostAsync(Request(), _ => Json(ResponsesBody), ct, modelsBody: ModelsBody);
        await Assert.That(status).IsEqualTo(200);
        await Assert.That(media).IsEqualTo("application/json");
        using JsonDocument body = JsonDocument.Parse(client);
        JsonElement root = body.RootElement;
        await Assert.That(root.GetProperty("type").GetString()).IsEqualTo("message");
        await Assert.That(root.GetProperty("role").GetString()).IsEqualTo("assistant");
        await Assert.That(root.GetProperty("content")[0].GetProperty("text").GetString()).IsEqualTo("answer");
        JsonElement usage = root.GetProperty("usage");
        await Assert.That(usage.GetProperty("input_tokens").GetInt32()).IsEqualTo(10);
        await Assert.That(usage.GetProperty("output_tokens").GetInt32()).IsEqualTo(3);
        await Assert.That(usage.GetProperty("cache_read_input_tokens").GetInt32()).IsEqualTo(2);
    }

    [Test, Timeout(10_000)]
    public async Task StreamAnswersWithTheOrderedClientEvents(CancellationToken ct)
    {
        string wire = await File.ReadAllTextAsync(
            Path.Combine(HostFixture.RepoRoot(), "bench", "scenarios", "s6", "response.sse"), ct);
        (int _, List<string> _, string? _, int status, byte[] client, string? media) =
            await PostAsync(Request(stream: true), _ => Sse(wire), ct, modelsBody: ModelsBody);
        await Assert.That(status).IsEqualTo(200);
        await Assert.That(media).IsEqualTo("text/event-stream");
        var events = new List<string>();
        foreach (string line in Encoding.UTF8.GetString(client).Split('\n'))
        {
            if (line.StartsWith("event: ", StringComparison.Ordinal))
            {
                events.Add(line["event: ".Length..]);
            }
        }

        await Assert.That(string.Join(",", events)).IsEqualTo(
            "message_start,content_block_start,content_block_delta,content_block_delta,content_block_stop,"
            + "content_block_start,content_block_delta,content_block_delta,content_block_stop,"
            + "content_block_start,content_block_delta,content_block_stop,message_delta,message_stop")
            .Because(Encoding.UTF8.GetString(client));
    }

    [Test,
     Arguments("stop-sequences",
         "Anthropic stop_sequences cannot be forwarded through the Responses execution path."),
     Arguments("service-tier",
         "Anthropic service_tier is not supported on the Responses execution path."),
     Arguments("builtin-tool",
         "Anthropic built-in/toolset \"bash_20250124\" cannot be translated to the Responses API."),
     Arguments("tool-addition",
         "A mid-conversation tool definition cannot be translated; declare the tool in `tools` instead."),
     Timeout(10_000)]
    public async Task RejectedRequestsNeverDispatch(string kind, string message, CancellationToken ct)
    {
        string request = kind switch
        {
            "stop-sequences" => Request("""{"stop_sequences":["STOP"]}"""),
            "service-tier" => Request("""{"service_tier":"auto"}"""),
            "builtin-tool" => Request("""{"tools":[{"type":"bash_20250124","name":"bash"}]}"""),
            _ => ToolAdditionRequest(),
        };

        (int calls, List<string> _, string? _, int status, byte[] client, _) =
            await PostAsync(request, _ => Json(ResponsesBody), ct, modelsBody: ModelsBody);
        await Assert.That(calls).IsEqualTo(0).Because(kind);
        await Assert.That(status).IsEqualTo(400).Because(kind);
        using JsonDocument body = JsonDocument.Parse(client);
        JsonElement root = body.RootElement;
        await Assert.That(root.GetProperty("type").GetString()).IsEqualTo("error").Because(kind);
        JsonElement error = root.GetProperty("error");
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("translation_error").Because(kind);
        // The Anthropic envelope carries no `code`; the pinned message text is the discriminant.
        await Assert.That(error.GetProperty("message").GetString()).IsEqualTo(message).Because(kind);
        await Assert.That(error.TryGetProperty("param", out _)).IsFalse().Because(kind);
    }

    [Test, Timeout(10_000)]
    public async Task FormatRoutesToResponsesAsTextFormat(CancellationToken ct)
    {
        const string extra = """{"output_config":{"format":{"type":"json_schema","name":"out","schema":{"type":"object"},"description":"why"}}}""";
        (int calls, List<string> bodies, string? _, int status, byte[] _, _) =
            await PostAsync(Request(extra), _ => Json(ResponsesBody), ct, modelsBody: ModelsBody);
        await Assert.That(calls).IsEqualTo(1);
        await Assert.That(status).IsEqualTo(200);
        using JsonDocument body = JsonDocument.Parse(bodies[0]);
        JsonElement format = body.RootElement.GetProperty("text").GetProperty("format");
        await Assert.That(format.GetProperty("type").GetString()).IsEqualTo("json_schema");
        await Assert.That(format.GetProperty("name").GetString()).IsEqualTo("out");
        await Assert.That(format.GetProperty("description").GetString()).IsEqualTo("why");
    }

    [Test, Timeout(10_000)]
    public async Task GuardViolationBecomesOneErrorFrame(CancellationToken ct)
    {
        (int _, List<string> _, string? _, int status, byte[] client, string? media) =
            await PostAsync(Request(stream: true), _ => Sse(GuardStream), ct, modelsBody: ModelsBody);
        await Assert.That(status).IsEqualTo(200);
        await Assert.That(media).IsEqualTo("text/event-stream");
        string text = Encoding.UTF8.GetString(client);
        var events = new List<string>();
        foreach (string line in text.Split('\n'))
        {
            if (line.StartsWith("event: ", StringComparison.Ordinal))
            {
                events.Add(line["event: ".Length..]);
            }
        }

        // The trip closes the open tool block, then one error frame ends the message: no
        // `message_delta` and no `message_stop` may follow it.
        await Assert.That(events[0]).IsEqualTo("message_start");
        await Assert.That(events.Contains("content_block_start")).IsTrue().Because(text);
        await Assert.That(events.FindAll(static name => name == "error").Count).IsEqualTo(1);
        await Assert.That(events[^1]).IsEqualTo("error");
        await Assert.That(events.IndexOf("content_block_stop") < events.IndexOf("error")).IsTrue().Because(text);
        await Assert.That(events.Contains("message_delta")).IsFalse().Because(text);
        await Assert.That(events.Contains("message_stop")).IsFalse().Because(text);
        await Assert.That(text).Contains(GuardMessage);
    }

    [Test, Timeout(10_000)]
    public async Task OverloadRetryFallsBackOnCopilotResponsesAndTranslatedChat(CancellationToken ct)
    {
        const string models = """
            {"data":[
              {"id":"mock-responses-only","supported_endpoints":["/responses"],"capabilities":{"supports":{"streaming":true},"limits":{}}},
              {"id":"mock-responses-thin","supported_endpoints":["/responses"],"capabilities":{"supports":{"streaming":true},"limits":{}}},
              {"id":"chat-only","supported_endpoints":["/chat/completions"],"capabilities":{"supports":{"streaming":true},"limits":{}}}
            ]}
            """;
        using var capture = new Capture();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: Clock(),
            jitter: static () => 0,
            upstreamQueueMaxRetries: 0,
            modelsBody: models,
            captureDirectory: capture.DirectoryPath,
            overloadFallbacks: Fallback("mock-responses-only", "mock-responses-thin"));
        app.Control.SetScript(MockEndpointMap.ResponsesPath, Capacity(), new MockScriptStep(Body: ResponsesBody));
        using HttpResponseMessage response = await app.Client.PostAsync("/v1/messages", Messages(Request()), ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        List<Call> calls = capture.At(MockEndpointMap.ResponsesPath);
        await Assert.That(calls.Count).IsEqualTo(2).Because("the fallback re-encodes on the same wire");
        await Assert.That(Model(calls[0].Body)).IsEqualTo("mock-responses-only");
        await Assert.That(Model(calls[1].Body)).IsEqualTo("mock-responses-thin");
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(0);

        // The same 529 with a Chat-only target falls back to translated Chat on /chat/completions.
        using var rejectedCapture = new Capture();
        await using TestApp rejected = await HostFixture.StartAsync(
            timeProvider: Clock(),
            jitter: static () => 0,
            upstreamQueueMaxRetries: 0,
            modelsBody: models,
            captureDirectory: rejectedCapture.DirectoryPath,
            overloadFallbacks: Fallback("mock-responses-only", "chat-only"));
        rejected.Control.SetScript(MockEndpointMap.ResponsesPath, Capacity());
        rejected.Control.SetScript(MockEndpointMap.ChatPath, new MockScriptStep(Body: ChatBody));
        using HttpResponseMessage rejectedResponse =
            await rejected.Client.PostAsync("/v1/messages", Messages(Request()), ct);
        await Assert.That((int)rejectedResponse.StatusCode).IsEqualTo(200);
        using JsonDocument payload = JsonDocument.Parse(await rejectedResponse.Content.ReadAsByteArrayAsync(ct));
        await Assert.That(payload.RootElement.GetProperty("model").GetString()).IsEqualTo("chat-only");
        List<Call> sourceCalls = rejectedCapture.At(MockEndpointMap.ResponsesPath);
        await Assert.That(sourceCalls.Count).IsEqualTo(1);
        await Assert.That(Model(sourceCalls[0].Body)).IsEqualTo("mock-responses-only");
        List<Call> chatCalls = rejectedCapture.At(MockEndpointMap.ChatPath);
        await Assert.That(chatCalls.Count).IsEqualTo(1);
        await Assert.That(Model(chatCalls[0].Body)).IsEqualTo("chat-only");
    }
}
