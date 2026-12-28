using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.ResponsesEmulator;
using Ghcp.Kernel.Wire;
using Ghcp.MockUpstream;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using static Ghcp.HostTests.RecoveryRouteProbe;
using CaptureEntry = Ghcp.HostTests.ResponsesEmulatorParityTests.ResponsesEmulatorCaptureEntry;
using Harness = Ghcp.HostTests.ResponsesEmulatorParityTests.ResponsesEmulatorHarness;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed partial class ResponsesEmulatorParityTests
{
    internal sealed record ResponsesEmulatorCaptureEntry(string Path, string Body, string Method)
    {
        public JsonNode Json => JsonNode.Parse(Body)!;
    }

    internal sealed class ResponsesEmulatorHarness : IAsyncDisposable
    {
        public required TestApp App { get; init; }

        public required List<CaptureEntry> Requests { get; init; }

        public ValueTask DisposeAsync() => App.DisposeAsync();
    }

    private sealed record HttpResult(int Status, string Body, string? Media);

    private static string FixturePath(string name) =>
        Path.Combine(HostFixture.RepoRoot(), "tests", "Ghcp.HostTests", "Fixtures", "ResponsesEmulator", name);

    private static string ReadFixture(string name) => File.ReadAllText(FixturePath(name));

    private static string ModelsJson => ReadFixture("models.json");

    private static MockScriptStep JsonStep(string body) => new(Body: body);

    private static MockScriptStep SseStep(string sse) => new(
        Headers: new Dictionary<string, string>(StringComparer.Ordinal) { ["Content-Type"] = "text/event-stream" },
        Body: sse);

    private static async Task<Harness> StartAsync(
        bool emulator = true,
        int ttlSeconds = 14400,
        TimeProvider? timeProvider = null,
        bool fallback = false,
        string? modelsBody = null,
        OverloadFallbackMap? overloadFallbacks = null,
        CancellationToken ct = default)
    {
        var requests = new List<CaptureEntry>();
        TestApp app = await HostFixture.StartAsync(
            timeProvider: timeProvider ?? new FakeTimeProvider(QueueFixtureClock.Start),
            jitter: static () => 0.5,
            upstreamQueueMaxRetries: 0,
            modelsBody: modelsBody ?? ModelsJson,
            responsesChatCompletionsFallback: fallback,
            responsesOfficialEmulator: emulator,
            responsesOfficialEmulatorTtlSeconds: ttlSeconds,
            overloadFallbacks: overloadFallbacks,
            wrapPrimary: inner =>
            {
                var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
                return new DelegateHttpHandler(async (message, token) =>
                {
                    string path = message.RequestUri?.AbsolutePath ?? string.Empty;
                    string body = message.Content is null ? string.Empty : await message.Content.ReadAsStringAsync(token);
                    lock (requests)
                    {
                        requests.Add(new CaptureEntry(path, body, message.Method.Method));
                    }

                    return await invoker.SendAsync(message, token);
                });
            });
        return new Harness { App = app, Requests = requests };
    }

    private static async Task<HttpResult> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        string? body,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        using HttpResponseMessage response = await client.SendAsync(request, ct);
        string text = await response.Content.ReadAsStringAsync(ct);
        return new HttpResult((int)response.StatusCode, text, response.Content.Headers.ContentType?.MediaType);
    }

    private static Task<HttpResult> PostAsync(TestApp app, string path, string body, CancellationToken ct) =>
        SendAsync(app.Client, HttpMethod.Post, path, body, ct);

    private static Task<HttpResult> GetAsync(TestApp app, string path, CancellationToken ct) =>
        SendAsync(app.Client, HttpMethod.Get, path, null, ct);

    private static Task<HttpResult> DeleteAsync(TestApp app, string path, CancellationToken ct) =>
        SendAsync(app.Client, HttpMethod.Delete, path, null, ct);

    private static List<CaptureEntry> At(Harness harness, string path)
    {
        lock (harness.Requests)
        {
            return [.. harness.Requests.Where(entry => entry.Path == path)];
        }
    }

    private static List<CaptureEntry> AtPrefix(Harness harness, string prefix)
    {
        lock (harness.Requests)
        {
            return [.. harness.Requests.Where(entry => entry.Path.StartsWith(prefix, StringComparison.Ordinal))];
        }
    }

    private static async Task AssertErrorAsync(
        HttpResult result,
        int status,
        string type,
        string message,
        string? param = null,
        string? code = null)
    {
        await Assert.That(result.Status).IsEqualTo(status).Because(result.Body);
        JsonObject error = (JsonObject)JsonNode.Parse(result.Body)!["error"]!;
        await Assert.That(error["type"]?.GetValue<string>()).IsEqualTo(type);
        await Assert.That(error["message"]?.GetValue<string>()).IsEqualTo(message);
        if (param is not null)
        {
            await Assert.That(error["param"]?.GetValue<string>()).IsEqualTo(param);
        }
        else
        {
            await Assert.That(error.ContainsKey("param")).IsFalse();
        }

        if (code is not null)
        {
            await Assert.That(error["code"]?.GetValue<string>()).IsEqualTo(code);
        }
        else
        {
            await Assert.That(error.ContainsKey("code")).IsFalse();
        }
    }

    private static string Canonical(JsonNode? node)
    {
        var builder = new StringBuilder();
        AppendCanonical(node, builder);
        return builder.ToString();

        static void AppendCanonical(JsonNode? current, StringBuilder target)
        {
            if (current is null)
            {
                target.Append("null");
                return;
            }

            if (current is JsonObject obj)
            {
                target.Append('{');
                bool first = true;
                foreach (KeyValuePair<string, JsonNode?> property in obj.OrderBy(static item => item.Key, StringComparer.Ordinal))
                {
                    if (!first)
                    {
                        target.Append(',');
                    }

                    first = false;
                    target.Append(JsonEncodedText.Encode(property.Key).ToString()).Append(':');
                    AppendCanonical(property.Value, target);
                }

                target.Append('}');
                return;
            }

            if (current is JsonArray array)
            {
                target.Append('[');
                bool firstItem = true;
                foreach (JsonNode? item in array)
                {
                    if (!firstItem)
                    {
                        target.Append(',');
                    }

                    firstItem = false;
                    AppendCanonical(item, target);
                }

                target.Append(']');
                return;
            }

            if (current is JsonValue value)
            {
                switch (value.GetValueKind())
                {
                    case JsonValueKind.String:
                        target.Append('"').Append(JsonEncodedText.Encode(value.GetValue<string>())).Append('"');
                        break;
                    case JsonValueKind.Number:
                        double number = double.Parse(value.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture);
                        target.Append(number == 0 ? "0" : number.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
                        break;
                    case JsonValueKind.True:
                        target.Append("true");
                        break;
                    case JsonValueKind.False:
                        target.Append("false");
                        break;
                    default:
                        target.Append("null");
                        break;
                }
            }
        }
    }

    private static bool ConvId(string? id)
    {
        if (id is not { Length: 37 } || !id.StartsWith("conv_", StringComparison.Ordinal))
        {
            return false;
        }

        for (int index = 5; index < id.Length; index++)
        {
            char character = id[index];
            if (character is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }
        }

        return true;
    }

    private static async Task<(PatchOutcome Outcome, int Status, string Body)> RunPipelineAsync(
        TestApp app,
        string body,
        CancellationToken ct)
    {
        var runner = app.Services.GetRequiredService<GenerativePipelineRunner>();
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/v1/responses";
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        context.RequestAborted = ct;
        var output = new MemoryStream();
        context.Response.Body = output;
        PatchOutcome outcome = await runner.ExecuteAsync(context, ClientProtocol.OpenAiResponses, ct)
            ?? throw new InvalidOperationException("Responses did not produce an outcome.");
        return (outcome, context.Response.StatusCode, Encoding.UTF8.GetString(output.ToArray()));
    }

    private static async Task<string> ReadFrameAsync(StreamReader reader, CancellationToken ct)
    {
        var builder = new StringBuilder();
        while (true)
        {
            string? line = await reader.ReadLineAsync(ct);
            if (line is null)
            {
                break;
            }

            builder.Append(line).Append('\n');
            if (line.Length == 0)
            {
                break;
            }
        }

        return builder.ToString();
    }

    private static ResponsesEmulatorState State(TestApp app) =>
        app.Services.GetRequiredService<AccountRuntimeTable>().DefaultRuntime.ResponsesEmulator
        ?? throw new InvalidOperationException("Emulator state not attached.");

    [Test, Timeout(10_000)]
    public async Task CreatePersistsAndRetrievesResponse(CancellationToken ct)
    {
        await using Harness harness = await StartAsync(ct: ct);
        harness.App.Control.SetScript(MockEndpointMap.ResponsesPath, JsonStep(ReadFixture("response-completed.json")));
        HttpResult created = await PostAsync(harness.App, "/v1/responses", """{"model":"gpt-4.1","input":"hi"}""", ct);
        await Assert.That(created.Status).IsEqualTo(200).Because(created.Body);
        JsonObject response = (JsonObject)JsonNode.Parse(created.Body)!;
        await Assert.That(response["id"]!.GetValue<string>()).IsEqualTo("resp_emu_completed");
        await Assert.That(response["model"]!.GetValue<string>()).IsEqualTo("gpt-4.1");
        await Assert.That(response["previous_response_id"]).IsNull();
        string conversation = response["conversation"]!["id"]!.GetValue<string>();
        await Assert.That(ConvId(conversation)).IsTrue().Because(conversation);
        await Assert.That(response["truncation"]).IsNull();
        await Assert.That(response["store"]!.GetValue<bool>()).IsTrue();
        await Assert.That(response["user"]).IsNull();
        await Assert.That(response["service_tier"]).IsNull();

        List<CaptureEntry> creates = At(harness, MockEndpointMap.ResponsesPath);
        await Assert.That(creates.Count).IsEqualTo(1);
        JsonObject upstream = creates[0].Json.AsObject();
        JsonArray input = upstream["input"]!.AsArray();
        await Assert.That(input.Count).IsEqualTo(1);
        await Assert.That(input[0]!["type"]!.GetValue<string>()).IsEqualTo("message");
        await Assert.That(input[0]!["role"]!.GetValue<string>()).IsEqualTo("user");
        await Assert.That(input[0]!["content"]!.GetValue<string>()).IsEqualTo("hi");
        await Assert.That(upstream["store"]!.GetValue<bool>()).IsFalse();
        await Assert.That(upstream.ContainsKey("conversation")).IsFalse();
        await Assert.That(upstream.ContainsKey("previous_response_id")).IsFalse();
        await Assert.That(upstream.ContainsKey("background")).IsFalse();

        HttpResult retrieved = await GetAsync(harness.App, "/v1/responses/resp_emu_completed", ct);
        await Assert.That(retrieved.Status).IsEqualTo(200).Because(retrieved.Body);
        await Assert.That(retrieved.Media).IsEqualTo("application/json");
        await Assert.That(Canonical(JsonNode.Parse(retrieved.Body))).IsEqualTo(Canonical(response));

        HttpResult items = await GetAsync(harness.App, "/v1/responses/resp_emu_completed/input_items", ct);
        await Assert.That(items.Status).IsEqualTo(200).Because(items.Body);
        JsonObject envelope = (JsonObject)JsonNode.Parse(items.Body)!;
        await Assert.That(envelope["object"]!.GetValue<string>()).IsEqualTo("list");
        await Assert.That(Canonical(envelope["data"])).IsEqualTo(Canonical(input));
        await Assert.That(AtPrefix(harness, "/responses/").Count).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task CreateWithStoreFalseDecoratesAndDoesNotPersist(CancellationToken ct)
    {
        await using Harness harness = await StartAsync(ct: ct);
        harness.App.Control.SetScript(MockEndpointMap.ResponsesPath, JsonStep(ReadFixture("response-completed.json")));
        HttpResult created = await PostAsync(
            harness.App,
            "/v1/responses",
            """{"model":"gpt-4.1","store":false,"input":"hi"}""",
            ct);
        await Assert.That(created.Status).IsEqualTo(200).Because(created.Body);
        JsonObject response = (JsonObject)JsonNode.Parse(created.Body)!;
        await Assert.That(response["store"]!.GetValue<bool>()).IsFalse();
        await Assert.That(ConvId(response["conversation"]!["id"]!.GetValue<string>())).IsTrue();

        HttpResult retrieve = await GetAsync(harness.App, "/v1/responses/resp_emu_completed", ct);
        await AssertErrorAsync(retrieve, 404, "invalid_request_error", "No response found with id 'resp_emu_completed'.");
        HttpResult items = await GetAsync(harness.App, "/v1/responses/resp_emu_completed/input_items", ct);
        await AssertErrorAsync(items, 404, "invalid_request_error", "No response input items found for id 'resp_emu_completed'.");
        ResponsesEmulatorSnapshot snapshot = State(harness.App).Snapshot();
        await Assert.That(snapshot).IsEqualTo(new ResponsesEmulatorSnapshot(0, 0, 0, 0, 0));
    }

    [Test, Timeout(10_000)]
    public async Task PreviousResponseIdContinuationExpandsUpstreamInput(CancellationToken ct)
    {
        await using Harness harness = await StartAsync(ct: ct);
        harness.App.Control.SetScript(
            MockEndpointMap.ResponsesPath,
            JsonStep(ReadFixture("response-completed.json")),
            JsonStep(ReadFixture("response-incomplete.json")));
        HttpResult first = await PostAsync(
            harness.App,
            "/v1/responses",
            """{"model":"gpt-4.1","input":"first question"}""",
            ct);
        await Assert.That(first.Status).IsEqualTo(200).Because(first.Body);
        JsonObject firstResponse = (JsonObject)JsonNode.Parse(first.Body)!;
        string conversation = firstResponse["conversation"]!["id"]!.GetValue<string>();

        HttpResult second = await PostAsync(
            harness.App,
            "/v1/responses",
            """{"model":"gpt-4.1","previous_response_id":"resp_emu_completed","input":"second question"}""",
            ct);
        await Assert.That(second.Status).IsEqualTo(200).Because(second.Body);
        JsonObject secondResponse = (JsonObject)JsonNode.Parse(second.Body)!;
        await Assert.That(secondResponse["previous_response_id"]!.GetValue<string>()).IsEqualTo("resp_emu_completed");
        await Assert.That(secondResponse["conversation"]!["id"]!.GetValue<string>()).IsEqualTo(conversation);

        List<CaptureEntry> creates = At(harness, MockEndpointMap.ResponsesPath);
        await Assert.That(creates.Count).IsEqualTo(2);
        JsonArray expectedHistory = new JsonArray();
        expectedHistory.Add((JsonNode?)JsonNode.Parse("""{"type":"message","role":"user","content":"first question"}"""));
        expectedHistory.Add((JsonNode?)JsonNode.Parse("""{"type":"message","role":"assistant","status":"completed","content":[{"type":"output_text","text":"completed ok"}]}"""));
        expectedHistory.Add((JsonNode?)JsonNode.Parse("""{"type":"message","role":"user","content":"second question"}"""));
        JsonArray actualHistory = (JsonArray)creates[1].Json["input"]!.DeepClone();
        await Assert.That(Canonical(actualHistory)).IsEqualTo(Canonical(expectedHistory));
        HttpResult items = await GetAsync(harness.App, "/v1/responses/resp_emu_incomplete/input_items", ct);
        await Assert.That(items.Status).IsEqualTo(200).Because(items.Body);
        await Assert.That(Canonical(JsonNode.Parse(items.Body)!["data"])).IsEqualTo(Canonical(expectedHistory));
    }

    [Test, Timeout(10_000)]
    public async Task ConversationContinuationUsesHeadWithNullPreviousResponseId(CancellationToken ct)
    {
        await using Harness harness = await StartAsync(ct: ct);
        harness.App.Control.SetScript(
            MockEndpointMap.ResponsesPath,
            JsonStep(ReadFixture("response-completed.json")),
            JsonStep(ReadFixture("response-incomplete.json")));
        HttpResult first = await PostAsync(
            harness.App,
            "/v1/responses",
            """{"model":"gpt-4.1","input":"first question"}""",
            ct);
        await Assert.That(first.Status).IsEqualTo(200).Because(first.Body);
        string conversation = JsonNode.Parse(first.Body)!["conversation"]!["id"]!.GetValue<string>();
        HttpResult second = await PostAsync(
            harness.App,
            "/v1/responses",
            "{\"model\":\"gpt-4.1\",\"conversation\":\"" + conversation + "\",\"input\":\"second question\"}",
            ct);
        await Assert.That(second.Status).IsEqualTo(200).Because(second.Body);
        JsonObject secondResponse = (JsonObject)JsonNode.Parse(second.Body)!;
        await Assert.That(secondResponse["previous_response_id"]).IsNull();
        await Assert.That(secondResponse["conversation"]!["id"]!.GetValue<string>()).IsEqualTo(conversation);

        List<CaptureEntry> creates = At(harness, MockEndpointMap.ResponsesPath);
        await Assert.That(creates.Count).IsEqualTo(2);
        JsonArray expectedHistory = new JsonArray();
        expectedHistory.Add((JsonNode?)JsonNode.Parse("""{"type":"message","role":"user","content":"first question"}"""));
        expectedHistory.Add((JsonNode?)JsonNode.Parse("""{"type":"message","role":"assistant","status":"completed","content":[{"type":"output_text","text":"completed ok"}]}"""));
        expectedHistory.Add((JsonNode?)JsonNode.Parse("""{"type":"message","role":"user","content":"second question"}"""));
        await Assert.That(Canonical(creates[1].Json["input"])).IsEqualTo(Canonical(expectedHistory));
        HttpResult items = await GetAsync(harness.App, "/v1/responses/resp_emu_incomplete/input_items", ct);
        await Assert.That(items.Status).IsEqualTo(200).Because(items.Body);
        await Assert.That(Canonical(JsonNode.Parse(items.Body)!["data"])).IsEqualTo(Canonical(expectedHistory));
    }

    [Test, Timeout(10_000)]
    public async Task StreamCreatePersistsTerminalAndReusesConversation(CancellationToken ct)
    {
        await using Harness harness = await StartAsync(ct: ct);
        harness.App.Control.SetScript(
            MockEndpointMap.ResponsesPath,
            SseStep(ReadFixture("stream-completed.sse")),
            JsonStep(ReadFixture("response-incomplete.json")));
        HttpResult stream = await PostAsync(
            harness.App,
            "/v1/responses",
            """{"model":"gpt-4.1","input":"stream hello","stream":true}""",
            ct);
        await Assert.That(stream.Status).IsEqualTo(200).Because(stream.Body);
        await Assert.That(stream.Media).IsEqualTo("text/event-stream");
        string? conversation = null;
        int responseFrames = 0;
        foreach (string line in stream.Body.Split('\n'))
        {
            if (!line.StartsWith("data: ", StringComparison.Ordinal))
            {
                continue;
            }

            JsonNode? data = JsonNode.Parse(line[6..]);
            if (data?["response"] is not JsonObject response)
            {
                continue;
            }

            responseFrames++;
            string frameConversation = response["conversation"]!["id"]!.GetValue<string>();
            conversation ??= frameConversation;
            await Assert.That(frameConversation).IsEqualTo(conversation);
            await Assert.That(response["store"]!.GetValue<bool>()).IsTrue();
            await Assert.That(response["previous_response_id"]).IsNull();
            await Assert.That(response["model"]!.GetValue<string>()).IsEqualTo("gpt-4.1");
        }

        await Assert.That(responseFrames).IsEqualTo(2);
        await Assert.That(ConvId(conversation)).IsTrue();

        HttpResult retrieved = await GetAsync(harness.App, "/v1/responses/resp_emu_stream", ct);
        await Assert.That(retrieved.Status).IsEqualTo(200).Because(retrieved.Body);
        JsonObject stored = (JsonObject)JsonNode.Parse(retrieved.Body)!;
        await Assert.That(stored["status"]!.GetValue<string>()).IsEqualTo("completed");
        await Assert.That(stored["conversation"]!["id"]!.GetValue<string>()).IsEqualTo(conversation);

        HttpResult second = await PostAsync(
            harness.App,
            "/v1/responses",
            "{\"model\":\"gpt-4.1\",\"conversation\":\"" + conversation + "\",\"input\":\"after stream\"}",
            ct);
        await Assert.That(second.Status).IsEqualTo(200).Because(second.Body);
        List<CaptureEntry> creates = At(harness, MockEndpointMap.ResponsesPath);
        await Assert.That(creates.Count).IsEqualTo(2);
        JsonArray expectedHistory = new JsonArray();
        expectedHistory.Add((JsonNode?)JsonNode.Parse("""{"type":"message","role":"user","content":"stream hello"}"""));
        expectedHistory.Add((JsonNode?)JsonNode.Parse("""{"type":"message","role":"assistant","status":"completed","content":[{"type":"output_text","text":"ok"}]}"""));
        expectedHistory.Add((JsonNode?)JsonNode.Parse("""{"type":"message","role":"user","content":"after stream"}"""));
        await Assert.That(Canonical(creates[1].Json["input"])).IsEqualTo(Canonical(expectedHistory));
    }

    [Test, Timeout(10_000)]
    public async Task StreamIncompleteAndFailedTerminalsPersistDecoratedResponses(CancellationToken ct)
    {
        await using Harness harness = await StartAsync(ct: ct);
        harness.App.Control.SetScript(
            MockEndpointMap.ResponsesPath,
            SseStep(ReadFixture("stream-incomplete.sse")),
            SseStep(ReadFixture("stream-failed.sse")));
        (PatchOutcome incompleteOutcome, int incompleteStatus, string incompleteBody) = await RunPipelineAsync(
            harness.App,
            """{"model":"gpt-4.1","input":"first","stream":true}""",
            ct);
        await Assert.That(incompleteStatus).IsEqualTo(200).Because(incompleteBody);
        await Assert.That(incompleteOutcome.Terminal).IsNotEqualTo(PatchTerminal.ResponseFailed);

        (PatchOutcome failedOutcome, int failedStatus, string failedBody) = await RunPipelineAsync(
            harness.App,
            """{"model":"gpt-4.1","input":"second","stream":true}""",
            ct);
        await Assert.That(failedStatus).IsEqualTo(200).Because(failedBody);
        await Assert.That(failedOutcome.Terminal).IsEqualTo(PatchTerminal.ResponseFailed);

        foreach ((string id, string status) in new[]
                 {
                     ("resp_emu_stream_incomplete", "incomplete"),
                     ("resp_emu_stream_failed", "failed"),
                 })
        {
            HttpResult retrieved = await GetAsync(harness.App, "/v1/responses/" + id, ct);
            await Assert.That(retrieved.Status).IsEqualTo(200).Because(id + ": " + retrieved.Body);
            JsonObject response = (JsonObject)JsonNode.Parse(retrieved.Body)!;
            await Assert.That(response["status"]!.GetValue<string>()).IsEqualTo(status);
            await Assert.That(response["store"]!.GetValue<bool>()).IsTrue();
            await Assert.That(ConvId(response["conversation"]!["id"]!.GetValue<string>())).IsTrue();
        }

        await Assert.That(At(harness, MockEndpointMap.ResponsesPath).Count).IsEqualTo(2);
    }

    [Test, Timeout(10_000)]
    public async Task StreamWithoutTerminalOrUpstreamErrorDoesNotPersist(CancellationToken ct)
    {
        await using Harness harness = await StartAsync(ct: ct);
        harness.App.Control.SetScript(
            MockEndpointMap.ResponsesPath,
            SseStep(ReadFixture("stream-eof.sse")),
            new MockScriptStep(Status: 500));
        (PatchOutcome eofOutcome, int eofStatus, string eofBody) = await RunPipelineAsync(
            harness.App,
            """{"model":"gpt-4.1","input":"eof","stream":true}""",
            ct);
        await Assert.That(eofStatus).IsEqualTo(200).Because(eofBody);
        await Assert.That(eofOutcome.Terminal).IsEqualTo(PatchTerminal.ResponseStreamEof);
        HttpResult retrieve = await GetAsync(harness.App, "/v1/responses/resp_emu_stream_eof", ct);
        await AssertErrorAsync(retrieve, 404, "invalid_request_error", "No response found with id 'resp_emu_stream_eof'.");

        HttpResult error = await PostAsync(
            harness.App,
            "/v1/responses",
            """{"model":"gpt-4.1","input":"upstream error"}""",
            ct);
        await Assert.That(error.Status).IsEqualTo(500).Because(error.Body);
        await Assert.That(State(harness.App).Snapshot()).IsEqualTo(new ResponsesEmulatorSnapshot(0, 0, 0, 0, 0));
        await Assert.That(At(harness, MockEndpointMap.ResponsesPath).Count).IsEqualTo(2);
    }

    [Test, Timeout(10_000)]
    public async Task StreamClientAbortDoesNotPersist(CancellationToken ct)
    {
        await using Harness harness = await StartAsync(ct: ct);
        const string created = "event: response.created\ndata: {\"type\":\"response.created\",\"response\":{\"id\":\"resp_emu_abort\",\"object\":\"response\",\"model\":\"gpt-4.1\",\"status\":\"in_progress\",\"output\":[]}}\n\n";
        MockScriptGate gate = harness.App.Control.ScriptGate("emu-abort");
        harness.App.Control.SetScript(
            MockEndpointMap.ResponsesPath,
            new MockScriptStep(
                Headers: new Dictionary<string, string>(StringComparer.Ordinal) { ["Content-Type"] = "text/event-stream" },
                Body: created,
                AfterBodyGate: "emu-abort"));
        using var aborted = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var request = new HttpRequestMessage(HttpMethod.Post, "/v1/responses")
        {
            Content = new StringContent(
                """{"model":"gpt-4.1","input":"abort","stream":true}""",
                Encoding.UTF8,
                "application/json"),
        };
        using HttpResponseMessage response = await harness.App.Client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            aborted.Token);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(aborted.Token));
        string firstFrame = await ReadFrameAsync(reader, aborted.Token);
        await Assert.That(firstFrame).Contains("event: response.created");
        await gate.Entered.WaitAsync(ct);
        await aborted.CancelAsync();
        response.Dispose();
        reader.Dispose();
        await gate.Cancelled.WaitAsync(ct);

        HttpResult retrieve = await GetAsync(harness.App, "/v1/responses/resp_emu_abort", ct);
        await AssertErrorAsync(retrieve, 404, "invalid_request_error", "No response found with id 'resp_emu_abort'.");
        await Assert.That(State(harness.App).Snapshot()).IsEqualTo(new ResponsesEmulatorSnapshot(0, 0, 0, 0, 0));
    }

    [Test, Timeout(10_000)]
    public async Task BackgroundTrueRejectedBeforeUpstream(CancellationToken ct)
    {
        await using Harness harness = await StartAsync(ct: ct);
        HttpResult result = await PostAsync(
            harness.App,
            "/v1/responses",
            """{"model":"gpt-4.1","background":true,"input":"hi"}""",
            ct);
        await AssertErrorAsync(
            result,
            400,
            "invalid_request_error",
            "background mode is not supported by the responses official emulator.",
            "background",
            "unsupported_background_mode");
        await Assert.That(At(harness, MockEndpointMap.ResponsesPath).Count).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task UnknownPreviousResponseIdRejectedBeforeUpstream(CancellationToken ct)
    {
        await using Harness harness = await StartAsync(ct: ct);
        HttpResult result = await PostAsync(
            harness.App,
            "/v1/responses",
            """{"model":"gpt-4.1","previous_response_id":"resp_missing","input":"hi"}""",
            ct);
        await AssertErrorAsync(
            result,
            400,
            "invalid_request_error",
            "The selected previous_response_id could not be resolved.",
            "previous_response_id");
        await Assert.That(At(harness, MockEndpointMap.ResponsesPath).Count).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task UnknownConversationRejectedBeforeUpstream(CancellationToken ct)
    {
        await using Harness harness = await StartAsync(ct: ct);
        foreach (string conversation in new[] { "\"conv_missing\"", """{"id":"conv_missing"}""" })
        {
            HttpResult result = await PostAsync(
                harness.App,
                "/v1/responses",
                "{\"model\":\"gpt-4.1\",\"conversation\":" + conversation + ",\"input\":\"hi\"}",
                ct);
            await AssertErrorAsync(
                result,
                400,
                "invalid_request_error",
                "The selected conversation could not be resolved.",
                "conversation");
        }

        await Assert.That(At(harness, MockEndpointMap.ResponsesPath).Count).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task PreviousResponseIdWithConversationRejectedByValidatorBeforeUpstream(CancellationToken ct)
    {
        await using Harness harness = await StartAsync(ct: ct);
        HttpResult result = await PostAsync(
            harness.App,
            "/v1/responses",
            """{"model":"gpt-4.1","previous_response_id":"resp_x","conversation":"conv_x","input":"hi"}""",
            ct);
        await Assert.That(result.Status).IsEqualTo(400).Because(result.Body);
        JsonObject error = (JsonObject)JsonNode.Parse(result.Body)!["error"]!;
        await Assert.That(error["type"]!.GetValue<string>()).IsEqualTo("invalid_request_error");
        await Assert.That(result.Body).Contains("previous_response_id cannot be used together with conversation");
        await Assert.That(At(harness, MockEndpointMap.ResponsesPath).Count).IsEqualTo(0);
    }
}
