using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.DashboardAccounts;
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

public sealed partial class ResponsesEmulatorParityTests
{
    [Test, Timeout(10_000)]
    public async Task FilteredInputItemsPersistedAndForwarded(CancellationToken ct)
    {
        await using Harness harness = await StartAsync(ct: ct);
        harness.App.Control.SetScript(MockEndpointMap.ResponsesPath, JsonStep(ReadFixture("response-completed.json")));
        const string requestBody = """
            {"model":"gpt-4.1","input":[
              {"type":"item_reference","id":"ref_1"},
              {"type":"function_call_output","call_id":"call_orphan","output":"orphan"},
              {"type":"message","role":"user","phase":"commentary","content":"hello __SUBAGENT_MARKER__{\"agent_id\":\"agent-1\"} tail"}
            ]}
            """;
        (PatchOutcome outcome, int status, string responseBody) = await RunPipelineAsync(harness.App, requestBody, ct);
        await Assert.That(status).IsEqualTo(200).Because(responseBody);
        await Assert.That(outcome.Effects).Contains("responses.store_disabled");
        await Assert.That(outcome.Effects.Any(static effect =>
            effect.StartsWith("responses.input_items_filtered:", StringComparison.Ordinal))).IsTrue();

        List<CaptureEntry> creates = At(harness, MockEndpointMap.ResponsesPath);
        await Assert.That(creates.Count).IsEqualTo(1);
        JsonArray forwarded = (JsonArray)creates[0].Json["input"]!.DeepClone();
        await Assert.That(forwarded.Any(static item => item?["type"]?.GetValue<string>() == "item_reference")).IsFalse();
        await Assert.That(forwarded.Any(static item => item?["type"]?.GetValue<string>() == "function_call_output")).IsFalse();
        await Assert.That(Canonical(forwarded)).DoesNotContain("__SUBAGENT_MARKER__");
        JsonObject message = forwarded.OfType<JsonObject>().Single(static item => item["role"]?.GetValue<string>() == "user");
        await Assert.That(message.AsObject().ContainsKey("phase")).IsFalse();

        HttpResult items = await GetAsync(harness.App, "/v1/responses/resp_emu_completed/input_items", ct);
        await Assert.That(items.Status).IsEqualTo(200).Because(items.Body);
        await Assert.That(Canonical(JsonNode.Parse(items.Body)!["data"])).IsEqualTo(Canonical(forwarded));
    }

    [Test, Timeout(10_000)]
    public async Task DecoratesModelTruncationUserAndServiceTierFromOriginalPayload(CancellationToken ct)
    {
        await using Harness harness = await StartAsync(ct: ct);
        harness.App.Control.SetScript(MockEndpointMap.ResponsesPath, JsonStep(ReadFixture("response-completed.json")));
        HttpResult created = await PostAsync(
            harness.App,
            "/v1/responses",
            """{"model":"gpt-4-1","truncation":"auto","user":"u1","service_tier":"priority","input":"hi"}""",
            ct);
        await Assert.That(created.Status).IsEqualTo(200).Because(created.Body);
        JsonNode response = JsonNode.Parse(created.Body)!;
        await Assert.That(response["model"]!.GetValue<string>()).IsEqualTo("gpt-4.1");
        await Assert.That(response["truncation"]!.GetValue<string>()).IsEqualTo("auto");
        await Assert.That(response["user"]!.GetValue<string>()).IsEqualTo("u1");
        await Assert.That(response["service_tier"]!.GetValue<string>()).IsEqualTo("priority");
        HttpResult retrieved = await GetAsync(harness.App, "/v1/responses/resp_emu_completed", ct);
        await Assert.That(retrieved.Status).IsEqualTo(200).Because(retrieved.Body);
        await Assert.That(Canonical(JsonNode.Parse(retrieved.Body))).IsEqualTo(Canonical(response));
    }

    [Test, Timeout(10_000)]
    public async Task DeleteRemovesStateAndLaterResourceRoutesReturn404(CancellationToken ct)
    {
        await using Harness harness = await StartAsync(ct: ct);
        harness.App.Control.SetScript(MockEndpointMap.ResponsesPath, JsonStep(ReadFixture("response-completed.json")));
        HttpResult created = await PostAsync(
            harness.App,
            "/v1/responses",
            """{"model":"gpt-4.1","input":"hi"}""",
            ct);
        await Assert.That(created.Status).IsEqualTo(200).Because(created.Body);

        HttpResult deleted = await DeleteAsync(harness.App, "/v1/responses/resp_emu_completed", ct);
        await Assert.That(deleted.Status).IsEqualTo(200).Because(deleted.Body);
        await Assert.That(Canonical(JsonNode.Parse(deleted.Body))).IsEqualTo(Canonical(JsonNode.Parse(
            """{"id":"resp_emu_completed","object":"response.deleted","deleted":true}""")));
        HttpResult retrieve = await GetAsync(harness.App, "/v1/responses/resp_emu_completed", ct);
        await AssertErrorAsync(retrieve, 404, "invalid_request_error", "No response found with id 'resp_emu_completed'.");
        HttpResult items = await GetAsync(harness.App, "/v1/responses/resp_emu_completed/input_items", ct);
        await AssertErrorAsync(items, 404, "invalid_request_error", "No response input items found for id 'resp_emu_completed'.");
        HttpResult secondDelete = await DeleteAsync(harness.App, "/v1/responses/resp_emu_completed", ct);
        await AssertErrorAsync(secondDelete, 404, "invalid_request_error", "No response found with id 'resp_emu_completed'.");
        await Assert.That(At(harness, MockEndpointMap.ResponsesPath).Count).IsEqualTo(1);
        await Assert.That(AtPrefix(harness, "/responses/").Count).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task ResourceRoutesValidateQueryLocallyAndNeverCallUpstream(CancellationToken ct)
    {
        await using Harness harness = await StartAsync(ct: ct);
        await AssertErrorAsync(
            await GetAsync(harness.App, "/v1/responses/resp_x?stream=true", ct),
            400,
            "invalid_request_error",
            "Streaming retrieval is not supported for GET /responses/{response_id}. Use POST /responses with stream=true instead.",
            "stream",
            "unsupported_streaming_retrieve");
        await AssertErrorAsync(
            await GetAsync(harness.App, "/v1/responses/resp_x?starting_after=bad", ct),
            400,
            "invalid_request_error",
            "Query parameter starting_after must be a non-negative integer.",
            "starting_after");
        await AssertErrorAsync(
            await GetAsync(harness.App, "/v1/responses/resp_x?include_obfuscation=TRUE", ct),
            400,
            "invalid_request_error",
            "Query parameter include_obfuscation must be true or false.",
            "include_obfuscation");
        await AssertErrorAsync(
            await GetAsync(harness.App, "/v1/responses/resp_x/input_items?limit=0", ct),
            400,
            "invalid_request_error",
            "Query parameter limit must be an integer between 1 and 100.",
            "limit");
        await AssertErrorAsync(
            await GetAsync(harness.App, "/v1/responses/resp_x/input_items?order=sideways", ct),
            400,
            "invalid_request_error",
            "Query parameter order must be \"asc\" or \"desc\".",
            "order");
        await Assert.That(AtPrefix(harness, "/responses").Count).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task TtlExpiryHidesResponseAndInputItemsOnFakeClock(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(QueueFixtureClock.Start);
        await using Harness harness = await StartAsync(ttlSeconds: 5, timeProvider: clock, ct: ct);
        harness.App.Control.SetScript(MockEndpointMap.ResponsesPath, JsonStep(ReadFixture("response-completed.json")));
        HttpResult created = await PostAsync(
            harness.App,
            "/v1/responses",
            """{"model":"gpt-4.1","input":"hi"}""",
            ct);
        await Assert.That(created.Status).IsEqualTo(200).Because(created.Body);
        HttpResult beforeRetrieve = await GetAsync(harness.App, "/v1/responses/resp_emu_completed", ct);
        await Assert.That(beforeRetrieve.Status).IsEqualTo(200).Because(beforeRetrieve.Body);
        HttpResult beforeItems = await GetAsync(harness.App, "/v1/responses/resp_emu_completed/input_items", ct);
        await Assert.That(beforeItems.Status).IsEqualTo(200).Because(beforeItems.Body);

        clock.Advance(TimeSpan.FromMilliseconds(5_000));
        await AssertErrorAsync(
            await GetAsync(harness.App, "/v1/responses/resp_emu_completed", ct),
            404,
            "invalid_request_error",
            "No response found with id 'resp_emu_completed'.");
        await AssertErrorAsync(
            await GetAsync(harness.App, "/v1/responses/resp_emu_completed/input_items", ct),
            404,
            "invalid_request_error",
            "No response input items found for id 'resp_emu_completed'.");
        await Assert.That(State(harness.App).Snapshot()).IsEqualTo(new ResponsesEmulatorSnapshot(0, 0, 0, 0, 0));
    }

    [Test, Timeout(10_000)]
    public async Task InputTokensLocalCountsContinuationAndNeverCallsUpstream(CancellationToken ct)
    {
        await using Harness harness = await StartAsync(ct: ct);
        harness.App.Control.SetScript(
            MockEndpointMap.ResponsesPath,
            JsonStep("""{"id":"resp_tok","object":"response","status":"completed","model":"gpt-4.1","output":[{"id":"msg_tok","type":"message","role":"assistant","status":"completed","content":[{"type":"output_text","text":"reply text","annotations":[]}]}]}"""));
        HttpResult created = await PostAsync(
            harness.App,
            "/v1/responses",
            """{"model":"gpt-4.1","input":"hello"}""",
            ct);
        await Assert.That(created.Status).IsEqualTo(200).Because(created.Body);

        using JsonDocument oracle = JsonDocument.Parse(File.ReadAllBytes(
            Path.Combine(HostFixture.RepoRoot(), "tests", "Ghcp.CodecTests", "Fixtures", "ResponsesEmulator", "input-tokens.oracle.json")));
        int continuationTokens = oracle.RootElement.EnumerateArray()
            .Single(row => row.GetProperty("name").GetString() == "continuation-previous-response-id")
            .GetProperty("value").GetProperty("input_tokens").GetInt32();
        int plainTokens = oracle.RootElement.EnumerateArray()
            .Single(row => row.GetProperty("name").GetString() == "normalized-string-input")
            .GetProperty("value").GetProperty("input_tokens").GetInt32();

        HttpResult continuation = await PostAsync(
            harness.App,
            "/v1/responses/input_tokens",
            """{"model":"gpt-4.1","previous_response_id":"resp_tok","input":"follow up"}""",
            ct);
        await Assert.That(continuation.Status).IsEqualTo(200).Because(continuation.Body);
        await Assert.That(continuation.Media).IsEqualTo("application/json");
        JsonNode continuationBody = JsonNode.Parse(continuation.Body)!;
        await Assert.That(continuationBody["object"]!.GetValue<string>()).IsEqualTo("response.input_tokens");
        await Assert.That(continuationBody["input_tokens"]!.GetValue<int>()).IsEqualTo(continuationTokens);

        HttpResult plain = await PostAsync(
            harness.App,
            "/v1/responses/input_tokens",
            """{"model":"gpt-4.1","input":"hello world"}""",
            ct);
        await Assert.That(plain.Status).IsEqualTo(200).Because(plain.Body);
        await Assert.That(JsonNode.Parse(plain.Body)!["input_tokens"]!.GetValue<int>()).IsEqualTo(plainTokens);
        await Assert.That(At(harness, MockEndpointMap.ResponsesPath).Count).IsEqualTo(1);
        await Assert.That(AtPrefix(harness, "/responses/input_tokens").Count).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task InputTokensRejectsAbsentOrUnknownModelAndBackgroundBeforeCounting(CancellationToken ct)
    {
        await using Harness harness = await StartAsync(ct: ct);
        foreach (string body in new[]
                 {
                     """{"input":"missing model"}""",
                     """{"model":"no-such-model","input":"hi"}""",
                 })
        {
            await AssertErrorAsync(
                await PostAsync(harness.App, "/v1/responses/input_tokens", body, ct),
                400,
                "invalid_request_error",
                "The selected model could not be resolved.",
                "model");
        }

        await AssertErrorAsync(
            await PostAsync(
                harness.App,
                "/v1/responses/input_tokens",
                """{"model":"gpt-4.1","background":true,"input":"hi"}""",
                ct),
            400,
            "invalid_request_error",
            "background mode is not supported by the responses official emulator.",
            "background",
            "unsupported_background_mode");
        await AssertErrorAsync(
            await PostAsync(
                harness.App,
                "/v1/responses/input_tokens",
                """{"model":"gpt-4.1","previous_response_id":"resp_missing","input":"hi"}""",
                ct),
            400,
            "invalid_request_error",
            "The selected previous_response_id could not be resolved.",
            "previous_response_id");
        await Assert.That(AtPrefix(harness, "/responses").Count).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task BridgeChatCellAcceptsStoreTrueDecoratesAndPersists(CancellationToken ct)
    {
        await using Harness harness = await StartAsync(fallback: true, ct: ct);
        string chat = ReadFixture("chat-response.json");
        harness.App.Control.SetScript(MockEndpointMap.ChatPath, JsonStep(chat), JsonStep(chat));
        string input = "hello __SUBAGENT_MARKER__{\"agent_id\":\"agent-1\"} tail";
        HttpResult first = await PostAsync(
            harness.App,
            "/v1/responses",
            "{\"model\":\"host-chat-bridge\",\"input\":\"" + input.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"}",
            ct);
        await Assert.That(first.Status).IsEqualTo(200).Because(first.Body);
        JsonObject response = (JsonObject)JsonNode.Parse(first.Body)!;
        string id = response["id"]!.GetValue<string>();
        await Assert.That(response["store"]!.GetValue<bool>()).IsTrue();
        await Assert.That(response["previous_response_id"]).IsNull();
        await Assert.That(ConvId(response["conversation"]!["id"]!.GetValue<string>())).IsTrue();
        await Assert.That(response["model"]!.GetValue<string>()).IsEqualTo("host-chat-bridge");
        List<CaptureEntry> chatCalls = At(harness, MockEndpointMap.ChatPath);
        await Assert.That(chatCalls.Count).IsEqualTo(1);
        await Assert.That(chatCalls[0].Json.AsObject().ContainsKey("store")).IsFalse();
        await Assert.That(chatCalls[0].Body).DoesNotContain("__SUBAGENT_MARKER__");

        HttpResult retrieved = await GetAsync(harness.App, "/v1/responses/" + id, ct);
        await Assert.That(retrieved.Status).IsEqualTo(200).Because(retrieved.Body);
        await Assert.That(Canonical(JsonNode.Parse(retrieved.Body))).IsEqualTo(Canonical(response));
        HttpResult items = await GetAsync(harness.App, "/v1/responses/" + id + "/input_items", ct);
        await Assert.That(items.Status).IsEqualTo(200).Because(items.Body);
        JsonArray storedItems = JsonNode.Parse(items.Body)!["data"]!.AsArray();
        await Assert.That(storedItems.Count).IsEqualTo(1);
        await Assert.That(Canonical(storedItems)).DoesNotContain("__SUBAGENT_MARKER__");
        ResponsesEmulatorSnapshot afterFirst = State(harness.App).Snapshot();
        await Assert.That(afterFirst).IsEqualTo(new ResponsesEmulatorSnapshot(1, 1, 1, 1, 0));

        HttpResult second = await PostAsync(
            harness.App,
            "/v1/responses",
            """{"model":"host-chat-bridge","store":false,"input":"not stored"}""",
            ct);
        await Assert.That(second.Status).IsEqualTo(200).Because(second.Body);
        JsonObject secondResponse = (JsonObject)JsonNode.Parse(second.Body)!;
        string secondId = secondResponse["id"]!.GetValue<string>();
        await Assert.That(secondResponse["store"]!.GetValue<bool>()).IsFalse();
        await Assert.That(ConvId(secondResponse["conversation"]!["id"]!.GetValue<string>())).IsTrue();
        await AssertErrorAsync(
            await GetAsync(harness.App, "/v1/responses/" + secondId, ct),
            404,
            "invalid_request_error",
            $"No response found with id '{secondId}'.");
        await Assert.That(State(harness.App).Snapshot()).IsEqualTo(afterFirst);
        await Assert.That(At(harness, MockEndpointMap.ChatPath).Count).IsEqualTo(2);
    }

    [Test, Timeout(10_000)]
    public async Task BridgeChatCellContinuationSharesEmulatorState(CancellationToken ct)
    {
        await using Harness harness = await StartAsync(fallback: true, ct: ct);
        string chat = ReadFixture("chat-response.json");
        harness.App.Control.SetScript(
            MockEndpointMap.ChatPath,
            JsonStep(chat),
            JsonStep(chat),
            JsonStep(chat));
        harness.App.Control.SetScript(MockEndpointMap.ResponsesPath, JsonStep(ReadFixture("response-completed.json")));

        HttpResult first = await PostAsync(
            harness.App,
            "/v1/responses",
            """{"model":"host-chat-bridge","input":"hello bridge"}""",
            ct);
        await Assert.That(first.Status).IsEqualTo(200).Because(first.Body);
        string bridgeId = JsonNode.Parse(first.Body)!["id"]!.GetValue<string>();
        HttpResult second = await PostAsync(
            harness.App,
            "/v1/responses",
            "{\"model\":\"host-chat-bridge\",\"previous_response_id\":\"" + bridgeId + "\",\"input\":\"bridge second\"}",
            ct);
        await Assert.That(second.Status).IsEqualTo(200).Because(second.Body);
        JsonObject secondResponse = (JsonObject)JsonNode.Parse(second.Body)!;
        await Assert.That(secondResponse["previous_response_id"]!.GetValue<string>()).IsEqualTo(bridgeId);
        List<CaptureEntry> chatCalls = At(harness, MockEndpointMap.ChatPath);
        await Assert.That(chatCalls.Count).IsEqualTo(2);
        await AssertMessageRolesAndTexts(chatCalls[1].Json["messages"]!.AsArray(),
            [("user", "hello bridge"), ("assistant", "bridge ok"), ("user", "bridge second")]);

        HttpResult nativeContinuation = await PostAsync(
            harness.App,
            "/v1/responses",
            "{\"model\":\"gpt-4.1\",\"previous_response_id\":\"" + bridgeId + "\",\"input\":\"native follow\"}",
            ct);
        await Assert.That(nativeContinuation.Status).IsEqualTo(200).Because(nativeContinuation.Body);
        JsonObject nativeResponse = (JsonObject)JsonNode.Parse(nativeContinuation.Body)!;
        await Assert.That(nativeResponse["previous_response_id"]!.GetValue<string>()).IsEqualTo(bridgeId);
        List<CaptureEntry> responsesCalls = At(harness, MockEndpointMap.ResponsesPath);
        await Assert.That(responsesCalls.Count).IsEqualTo(1);
        await AssertInputRolesAndTexts(responsesCalls[0].Json["input"]!.AsArray(),
            [("user", "hello bridge"), ("assistant", "bridge ok"), ("user", "native follow")]);
        string nativeId = nativeResponse["id"]!.GetValue<string>();

        HttpResult bridgeAgain = await PostAsync(
            harness.App,
            "/v1/responses",
            "{\"model\":\"host-chat-bridge\",\"previous_response_id\":\"" + nativeId + "\",\"input\":\"bridge follow\"}",
            ct);
        await Assert.That(bridgeAgain.Status).IsEqualTo(200).Because(bridgeAgain.Body);
        JsonObject bridgeAgainResponse = (JsonObject)JsonNode.Parse(bridgeAgain.Body)!;
        await Assert.That(bridgeAgainResponse["previous_response_id"]!.GetValue<string>()).IsEqualTo(nativeId);
        chatCalls = At(harness, MockEndpointMap.ChatPath);
        await Assert.That(chatCalls.Count).IsEqualTo(3);
        await AssertMessageRolesAndTexts(chatCalls[2].Json["messages"]!.AsArray(),
        [
            ("user", "hello bridge"),
            ("assistant", "bridge ok"),
            ("user", "native follow"),
            ("assistant", "completed ok"),
            ("user", "bridge follow"),
        ]);
    }

    private static async Task AssertMessageRolesAndTexts(JsonArray messages, (string Role, string Text)[] expected)
    {
        await Assert.That(messages.Count).IsEqualTo(expected.Length);
        for (int index = 0; index < expected.Length; index++)
        {
            JsonNode message = messages[index]!;
            await Assert.That(message["role"]!.GetValue<string>()).IsEqualTo(expected[index].Role);
            string text = ExtractText(message["content"]);
            await Assert.That(text).IsEqualTo(expected[index].Text);
        }
    }

    private static async Task AssertInputRolesAndTexts(JsonArray items, (string Role, string Text)[] expected)
    {
        await Assert.That(items.Count).IsEqualTo(expected.Length);
        for (int index = 0; index < expected.Length; index++)
        {
            JsonNode item = items[index]!;
            await Assert.That(item["role"]!.GetValue<string>()).IsEqualTo(expected[index].Role);
            string text = ExtractText(item["content"]);
            await Assert.That(text).IsEqualTo(expected[index].Text);
        }
    }

    private static string ExtractText(JsonNode? content)
    {
        if (content is JsonValue value && value.TryGetValue(out string? text))
        {
            return text ?? string.Empty;
        }

        if (content is JsonArray parts)
        {
            return string.Concat(parts.Select(static part =>
                part?["text"]?.GetValue<string>()
                ?? part?["content"]?.GetValue<string>()
                ?? string.Empty));
        }

        return content?["text"]?.GetValue<string>() ?? string.Empty;
    }

    [Test, Timeout(10_000)]
    public async Task BridgeMessagesCellAcceptsStoreTrueDecoratesAndPersists(CancellationToken ct)
    {
        await using Harness harness = await StartAsync(ct: ct);
        harness.App.Control.SetScript(MockEndpointMap.MessagesPath, JsonStep(ReadFixture("messages-response.json")));
        HttpResult created = await PostAsync(
            harness.App,
            "/v1/responses",
            """{"model":"claude-sonnet-4.5","input":"messages hello"}""",
            ct);
        await Assert.That(created.Status).IsEqualTo(200).Because(created.Body);
        JsonObject response = (JsonObject)JsonNode.Parse(created.Body)!;
        string id = response["id"]!.GetValue<string>();
        await Assert.That(response["model"]!.GetValue<string>()).IsEqualTo("claude-sonnet-4.5");
        await Assert.That(response["store"]!.GetValue<bool>()).IsTrue();
        await Assert.That(response["previous_response_id"]).IsNull();
        await Assert.That(ConvId(response["conversation"]!["id"]!.GetValue<string>())).IsTrue();
        await Assert.That(At(harness, MockEndpointMap.MessagesPath).Count).IsEqualTo(1);
        await Assert.That(At(harness, MockEndpointMap.ResponsesPath).Count).IsEqualTo(0);

        HttpResult retrieved = await GetAsync(harness.App, "/v1/responses/" + id, ct);
        await Assert.That(retrieved.Status).IsEqualTo(200).Because(retrieved.Body);
        await Assert.That(Canonical(JsonNode.Parse(retrieved.Body))).IsEqualTo(Canonical(response));
        HttpResult items = await GetAsync(harness.App, "/v1/responses/" + id + "/input_items", ct);
        await Assert.That(items.Status).IsEqualTo(200).Because(items.Body);
        JsonArray expectedInput = JsonNode.Parse(
            """[{"type":"message","role":"user","content":"messages hello"}]""")!.AsArray();
        await Assert.That(Canonical(JsonNode.Parse(items.Body)!["data"])).IsEqualTo(Canonical(expectedInput));
    }

    [Test, Timeout(10_000)]
    public async Task FallbackPersistsServedTargetResponseAndInputItems(CancellationToken ct)
    {
        await using Harness harness = await StartAsync(
            overloadFallbacks: Fallback("gpt-4.1", "claude-sonnet-4.5"),
            ct: ct);
        harness.App.Control.SetScript(MockEndpointMap.ResponsesPath, Capacity(529, retryAfter: "0"));
        harness.App.Control.SetScript(MockEndpointMap.MessagesPath, JsonStep(ReadFixture("messages-response.json")));
        HttpResult result = await PostAsync(
            harness.App,
            "/v1/responses",
            """{"model":"gpt-4.1","input":"fallback hello"}""",
            ct);
        await Assert.That(result.Status).IsEqualTo(200).Because(result.Body);
        JsonObject response = (JsonObject)JsonNode.Parse(result.Body)!;
        string id = response["id"]!.GetValue<string>();
        await Assert.That(response["model"]!.GetValue<string>()).IsEqualTo("claude-sonnet-4.5");
        await Assert.That(response["store"]!.GetValue<bool>()).IsTrue();
        await Assert.That(ConvId(response["conversation"]!["id"]!.GetValue<string>())).IsTrue();

        HttpResult retrieved = await GetAsync(harness.App, "/v1/responses/" + id, ct);
        await Assert.That(retrieved.Status).IsEqualTo(200).Because(retrieved.Body);
        JsonObject stored = (JsonObject)JsonNode.Parse(retrieved.Body)!;
        await Assert.That(stored["model"]!.GetValue<string>()).IsEqualTo("claude-sonnet-4.5");
        await Assert.That(Canonical(stored)).IsEqualTo(Canonical(response));
        HttpResult items = await GetAsync(harness.App, "/v1/responses/" + id + "/input_items", ct);
        await Assert.That(items.Status).IsEqualTo(200).Because(items.Body);
        JsonArray expectedInput = JsonNode.Parse(
            """[{"type":"message","role":"user","content":"fallback hello"}]""")!.AsArray();
        await Assert.That(Canonical(JsonNode.Parse(items.Body)!["data"])).IsEqualTo(Canonical(expectedInput));
        await Assert.That(At(harness, MockEndpointMap.ResponsesPath).Count).IsEqualTo(1);
        await Assert.That(At(harness, MockEndpointMap.MessagesPath).Count).IsEqualTo(1);
        await Assert.That(State(harness.App).Snapshot()).IsEqualTo(new ResponsesEmulatorSnapshot(1, 1, 1, 1, 0));
    }

    [Test, Timeout(10_000)]
    public async Task RoutedAccountsHaveIsolatedEmulatorState(CancellationToken ct)
    {
        const string bodyA = """{"id":"resp_emu_shared","object":"response","status":"completed","model":"gpt-4.1","output":[{"id":"msg_a","type":"message","role":"assistant","status":"completed","content":[{"type":"output_text","text":"from a","annotations":[]}]}]}""";
        const string bodyB = """{"id":"resp_emu_shared","object":"response","status":"completed","model":"gpt-4.1","output":[{"id":"msg_b","type":"message","role":"assistant","status":"completed","content":[{"type":"output_text","text":"from b","annotations":[]}]}]}""";
        var scriptsA = new Dictionary<string, MockScriptStep[]>(StringComparer.Ordinal)
        {
            [MockEndpointMap.ResponsesPath] = [JsonStep(bodyA)],
        };
        var scriptsB = new Dictionary<string, MockScriptStep[]>(StringComparer.Ordinal)
        {
            [MockEndpointMap.ResponsesPath] = [JsonStep(bodyB)],
        };
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(
        [
            RoutedHostApp.Account("a", ModelsJson, scriptsA),
            RoutedHostApp.Account("b", ModelsJson, scriptsB),
        ], responsesOfficialEmulator: true);

        HttpResult createA = await RoutedSendAsync(app, HttpMethod.Post, "/v1/responses",
            """{"model":"gpt-4.1","input":"from a"}""", "a.localhost", ct);
        await Assert.That(createA.Status).IsEqualTo(200).Because(createA.Body);
        await Assert.That(JsonNode.Parse(createA.Body)!["id"]!.GetValue<string>()).IsEqualTo("resp_emu_shared");
        HttpResult retrieveA = await RoutedSendAsync(app, HttpMethod.Get, "/v1/responses/resp_emu_shared", null, "a.localhost", ct);
        await Assert.That(retrieveA.Status).IsEqualTo(200).Because(retrieveA.Body);
        HttpResult retrieveBMissing = await RoutedSendAsync(app, HttpMethod.Get, "/v1/responses/resp_emu_shared", null, "b.localhost", ct);
        await AssertErrorAsync(retrieveBMissing, 404, "invalid_request_error", "No response found with id 'resp_emu_shared'.");

        HttpResult createB = await RoutedSendAsync(app, HttpMethod.Post, "/v1/responses",
            """{"model":"gpt-4.1","input":"from b"}""", "b.localhost", ct);
        await Assert.That(createB.Status).IsEqualTo(200).Because(createB.Body);
        await Assert.That(JsonNode.Parse(createB.Body)!["id"]!.GetValue<string>()).IsEqualTo("resp_emu_shared");
        HttpResult retrieveAAfter = await RoutedSendAsync(app, HttpMethod.Get, "/v1/responses/resp_emu_shared", null, "a.localhost", ct);
        HttpResult retrieveBAfter = await RoutedSendAsync(app, HttpMethod.Get, "/v1/responses/resp_emu_shared", null, "b.localhost", ct);
        await Assert.That(retrieveAAfter.Status).IsEqualTo(200);
        await Assert.That(retrieveBAfter.Status).IsEqualTo(200);
        await Assert.That(JsonNode.Parse(retrieveAAfter.Body)!["output"]![0]!["content"]![0]!["text"]!.GetValue<string>())
            .IsEqualTo("from a");
        await Assert.That(JsonNode.Parse(retrieveBAfter.Body)!["output"]![0]!["content"]![0]!["text"]!.GetValue<string>())
            .IsEqualTo("from b");

        ResponsesEmulatorState stateA = app.Table.Runtimes["a"].ResponsesEmulator!;
        ResponsesEmulatorState stateB = app.Table.Runtimes["b"].ResponsesEmulator!;
        await Assert.That(stateA.Snapshot()).IsEqualTo(new ResponsesEmulatorSnapshot(1, 1, 1, 1, 0));
        await Assert.That(stateB.Snapshot()).IsEqualTo(new ResponsesEmulatorSnapshot(1, 1, 1, 1, 0));
        await Assert.That(stateA.GetInputItems("resp_emu_shared")![0]!["content"]!.GetValue<string>()).IsEqualTo("from a");
        await Assert.That(stateB.GetInputItems("resp_emu_shared")![0]!["content"]!.GetValue<string>()).IsEqualTo("from b");
    }

    [Test, Timeout(10_000)]
    public async Task DashboardAddedAccountUsesEmulatorAndRemovalDisposesState(CancellationToken ct)
    {
        var clock = new TimerTrackingClock(QueueFixtureClock.Start);
        var work = new MockAccount
        {
            Name = "work",
            GitHubToken = MockCredentials.DeviceFlowGitHubToken,
            CopilotToken = "mock-copilot-work",
            ModelsBody = ModelsJson,
            Script = new Dictionary<string, MockScriptStep[]>(StringComparer.Ordinal)
            {
                [MockEndpointMap.ResponsesPath] = [JsonStep(ReadFixture("response-completed.json"))],
            },
        };
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(
            [RoutedHostApp.Account("a")],
            extraMockAccounts: [work],
            deviceScript: "token",
            timeProvider: clock,
            responsesOfficialEmulator: true);

        HttpResult accepted = await RoutedSendAsync(
            app,
            HttpMethod.Post,
            "/dashboard/api/accounts",
            """{"accountName":"work","hostname":"work.localhost"}""",
            "base.localhost",
            ct);
        await Assert.That(accepted.Status).IsEqualTo(202).Because(accepted.Body);
        string authId = JsonNode.Parse(accepted.Body)!["authentication"]!["id"]!.GetValue<string>();
        AccountAuthenticationSession session = await WaitForAuthenticationAsync(app, authId, ct);
        await Assert.That(session.State).IsEqualTo("succeeded");

        AccountRuntime runtime = app.Table.Runtimes["work"];
        ResponsesEmulatorState state = runtime.ResponsesEmulator
            ?? throw new InvalidOperationException("Dashboard-added runtime has no emulator state.");
        await Assert.That(state.Snapshot()).IsEqualTo(new ResponsesEmulatorSnapshot(0, 0, 0, 0, 0));

        HttpResult created = await RoutedSendAsync(
            app,
            HttpMethod.Post,
            "/v1/responses",
            """{"model":"gpt-4.1","input":"dashboard hello"}""",
            "work.localhost",
            ct);
        await Assert.That(created.Status).IsEqualTo(200).Because(created.Body);
        JsonObject response = (JsonObject)JsonNode.Parse(created.Body)!;
        await Assert.That(response["id"]!.GetValue<string>()).IsEqualTo("resp_emu_completed");
        await Assert.That(response["model"]!.GetValue<string>()).IsEqualTo("gpt-4.1");
        await Assert.That(response["store"]!.GetValue<bool>()).IsTrue();
        await Assert.That(ConvId(response["conversation"]!["id"]!.GetValue<string>())).IsTrue();

        List<JsonObject> captures = ReadCaptures(app);
        JsonObject upstream = captures.Single(static entry =>
            entry["method"]?.GetValue<string>() == "POST"
            && entry["path"]?.GetValue<string>() == MockEndpointMap.ResponsesPath);
        JsonObject upstreamBody = (JsonObject)JsonNode.Parse(upstream["body"]!.GetValue<string>())!;
        await Assert.That(upstreamBody["input"]![0]!["content"]!.GetValue<string>()).IsEqualTo("dashboard hello");
        await Assert.That(upstreamBody["store"]!.GetValue<bool>()).IsFalse();
        await Assert.That(upstreamBody.ContainsKey("conversation")).IsFalse();
        await Assert.That(upstreamBody.ContainsKey("previous_response_id")).IsFalse();
        await Assert.That(state.Snapshot()).IsEqualTo(new ResponsesEmulatorSnapshot(1, 1, 1, 1, 0));
        await Assert.That(clock.ActiveTimersFor(state)).IsEqualTo(1);

        HttpResult retrieved = await RoutedSendAsync(
            app,
            HttpMethod.Get,
            "/v1/responses/resp_emu_completed",
            null,
            "work.localhost",
            ct);
        await Assert.That(retrieved.Status).IsEqualTo(200).Because(retrieved.Body);
        await Assert.That(Canonical(JsonNode.Parse(retrieved.Body))).IsEqualTo(Canonical(response));

        List<JsonObject> beforeMissing = ReadCaptures(app);
        HttpResult missing = await RoutedSendAsync(
            app,
            HttpMethod.Get,
            "/v1/responses/resp_missing",
            null,
            "work.localhost",
            ct);
        await AssertErrorAsync(missing, 404, "invalid_request_error", "No response found with id 'resp_missing'.");
        await Assert.That(ReadCaptures(app).Count).IsEqualTo(beforeMissing.Count);

        HttpResult removed = await RoutedSendAsync(
            app,
            HttpMethod.Delete,
            "/dashboard/api/accounts/work",
            null,
            "base.localhost",
            ct);
        await Assert.That(removed.Status).IsEqualTo(200).Because(removed.Body);
        await Assert.That(app.Table.Runtimes.ContainsKey("work")).IsFalse();
        await Assert.That(state.Snapshot()).IsEqualTo(new ResponsesEmulatorSnapshot(0, 0, 0, 0, 0));
        await Assert.That(clock.ActiveTimersFor(state)).IsEqualTo(0);
    }

    private static async Task<AccountAuthenticationSession> WaitForAuthenticationAsync(
        RoutedHostApp app,
        string id,
        CancellationToken ct)
    {
        AccountAuthenticationOrchestrator orchestrator =
            app.Services.GetRequiredService<AccountAuthenticationOrchestrator>();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            AccountAuthenticationSession? session = orchestrator.GetAuthenticationSession(id)
                ?? throw new InvalidOperationException("Authentication session was not found.");
            if (!string.Equals(session.State, "pending", StringComparison.Ordinal))
            {
                return session;
            }

            await Task.Yield();
        }
    }

    private static List<JsonObject> ReadCaptures(RoutedHostApp app)
    {
        var entries = new List<JsonObject>();
        foreach (string file in Directory.GetFiles(app.CaptureDirectory, "requests-*.jsonl"))
        {
            foreach (string line in File.ReadLines(file))
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    entries.Add((JsonObject)JsonNode.Parse(line)!);
                }
            }
        }

        return entries;
    }

    private sealed class TimerTrackingClock(DateTimeOffset start) : FakeTimeProvider(start)
    {
        private readonly List<TimerTrackingTimer> _timers = [];

        public int ActiveTimersFor(object state)
        {
            lock (_timers)
            {
                return _timers.Count(timer => timer.IsActive && ReferenceEquals(timer.State, state));
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ITimer inner = base.CreateTimer(callback, state, dueTime, period);
            var timer = new TimerTrackingTimer(inner, state);
            lock (_timers)
            {
                _timers.Add(timer);
            }

            return timer;
        }
    }

    private sealed class TimerTrackingTimer(ITimer inner, object? state) : ITimer
    {
        private int _active = 1;

        public object? State => state;

        public bool IsActive => Volatile.Read(ref _active) == 1;

        public bool Change(TimeSpan dueTime, TimeSpan period) => inner.Change(dueTime, period);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _active, 0) == 1)
            {
                inner.Dispose();
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private static async Task<HttpResult> RoutedSendAsync(
        RoutedHostApp app,
        HttpMethod method,
        string path,
        string? body,
        string host,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, "http://localhost" + path);
        request.Headers.TryAddWithoutValidation("Host", host);
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        using HttpResponseMessage response = await app.Client.SendAsync(request, ct);
        string text = await response.Content.ReadAsStringAsync(ct);
        return new HttpResult((int)response.StatusCode, text, response.Content.Headers.ContentType?.MediaType);
    }
}
