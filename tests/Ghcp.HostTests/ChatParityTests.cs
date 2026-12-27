using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Ghcp.Features.ChatCompletions;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.UpstreamRecovery;
using Ghcp.Kernel.UpstreamCredentials;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class ChatParityTests
{
    private const string DefaultResponseJson = """{"id":"x","object":"chat.completion","created":1,"model":"m","choices":[{"index":0,"finish_reason":"stop","logprobs":null,"message":{"role":"assistant","content":"ok"}}]}""";
    private const string DefaultRequestBody = """{"model":"m","messages":[{"role":"user","content":"x"}]}""";

    [Test, Timeout(10_000)]
    [Arguments("""{"model":"m","messages":[{"role":"user","content":"a\ud800"}]}""",
        """{"model":"m","messages":[{"role":"user","content":"a\ud800"}]}""")]
    [Arguments("""{"model":"m","messages":[{"role":"user","content":[{"type":"text","text":"a\udc00"}]}]}""",
        """{"model":"m","messages":[{"role":"user","content":"a\udc00"}]}""")]
    [Arguments("""{"model":"m","messages":[{"role":"assistant","content":null,"tool_calls":[{"id":"c","type":"function","function":{"name":"f\ud800","arguments":"a\udc00"}}]}]}""",
        """{"model":"m","messages":[{"role":"assistant","content":null,"tool_calls":[{"id":"c","type":"function","function":{"name":"f\ud800","arguments":"a\udc00"}}],"copilot_cache_control":{"type":"ephemeral"}}]}""")]
    [Arguments("""{"model":"m\ud800","messages":[{"role":"user","content":"x"}]}""",
        """{"model":"m\ud800","messages":[{"role":"user","content":"x"}]}""")]
    [Arguments("""{"model":"m","messages":[{"role":"user","content":"a\ud800<system-reminder>__SUBAGENT_MARKER__{}</system-reminder>"}]}""",
        """{"model":"m","messages":[{"role":"user","content":"a\ud800"}]}""")]
    [Arguments("""{"model":"m","messages":[{"role":"user","content":"x<system-reminder>__SUBAGENT_MARKER__{\"ignored\":\"\ud800\"}</system-reminder>"}]}""",
        """{"model":"m","messages":[{"role":"user","content":"x"}]}""")]
    public async Task LoneSurrogateEscapesReachUpstreamUnchanged(string input, string expected, CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        harness.EnqueueJson(DefaultResponseJson);
        await harness.ExecuteAsync(input, ct: ct);

        await Assert.That(harness.ChatRequests.Single().BodyText).IsEqualTo(expected);
    }

    [Test, Timeout(10_000)]
    [Arguments(DefaultRequestBody, DefaultRequestBody)]
    [Arguments("""{"model":"m","messages":[{"role":"user","content":"x"}],"max_tokens":5}""",
        """{"model":"m","messages":[{"role":"user","content":"x"}],"max_completion_tokens":5}""")]
    public async Task LeadingUtf8BomIsNotForwarded(string input, string expected, CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        harness.EnqueueJson(DefaultResponseJson);
        await harness.ExecuteAsync([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(input)], ct: ct);

        await Assert.That(harness.ChatRequests.Single().BodyText).IsEqualTo(expected);
    }

    [Test, Timeout(10_000)]
    public async Task ValidRequestIsShapedAndCarriesTheNewHeaders(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        harness.EnqueueJson(DefaultResponseJson);
        ResponseResult response = await harness.ExecuteAsync("""{"model":"m","messages":[{"role":"user","content":"x"}],"max_tokens":5,"metadata":{"a":1}}""", ct: ct);

        await Assert.That(response.StatusCode).IsEqualTo(200);
        await Assert.That(response.ContentType).IsEqualTo("application/json");
        CapturedRequest captured = harness.ChatRequests.Single();
        await Assert.That(captured.Path).IsEqualTo("/chat/completions");
        await Assert.That(captured.BodyText).IsEqualTo("""{"model":"m","messages":[{"role":"user","content":"x"}],"max_completion_tokens":5}""");
        await Assert.That(captured.Header("X-Initiator")).IsEqualTo("user");
        await Assert.That(captured.Header("X-Interaction-Type")).IsEqualTo("conversation-user");
        await Assert.That(Guid.TryParse(captured.Header("X-Interaction-Id"), out _)).IsTrue();
        await Assert.That(captured.Header("x-github-api-version")).IsEqualTo("2025-04-01");
        await Assert.That(captured.HasHeader("copilot-vision-request")).IsFalse();
        await Assert.That(captured.HasHeader("x-request-id")).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task CatalogDefaultMaxCompletionTokensIsApplied(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        harness.EnqueueJson(DefaultResponseJson);
        ResponseResult response = await harness.ExecuteAsync("""{"model":"claude-opus-5.5","messages":[{"role":"user","content":"x"}]}""", ct: ct);

        await Assert.That(response.StatusCode).IsEqualTo(200);
        await Assert.That(harness.ChatRequests.Single().BodyText.Contains("\"max_completion_tokens\":32000", StringComparison.Ordinal)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task DashDotModelIdIsResolvedInTheRequestBody(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        harness.EnqueueJson(DefaultResponseJson);
        await harness.ExecuteAsync("""{"model":"claude-opus-5-5","messages":[{"role":"user","content":"x"}]}""", ct: ct);

        string body = harness.ChatRequests.Single().BodyText;
        await Assert.That(body.Contains("\"model\":\"claude-opus-5.5\"", StringComparison.Ordinal)).IsTrue().Because(body);
        await Assert.That(body.Contains("\"max_completion_tokens\":32000", StringComparison.Ordinal)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task ImageOnlyModelIsRejectedBeforeAnyUpstreamCall(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        ResponseResult response = await harness.ExecuteAsync("""{"model":"image-only","messages":[{"role":"user","content":"x"}]}""", ct: ct);

        await Assert.That(response.StatusCode).IsEqualTo(400);
        await Assert.That(harness.ChatRequests.Count).IsEqualTo(0);
        using JsonDocument document = JsonDocument.Parse(response.Body);
        JsonElement error = document.RootElement.GetProperty("error");
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("invalid_request_error");
        await Assert.That(error.GetProperty("param").GetString()).IsEqualTo("model");
        await Assert.That(error.GetProperty("message").GetString()).IsEqualTo("This model only supports Images. Use /v1/images/generations or /v1/images/edits.");
    }

    [Test, Timeout(10_000)]
    public async Task ValidationFailureReturnsDetailsWithoutCallingUpstream(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        ResponseResult response = await harness.ExecuteAsync("""{"model":"","messages":[{"role":"user","content":"x"}],"top_k":1}""", ct: ct);

        await Assert.That(response.StatusCode).IsEqualTo(400);
        await Assert.That(harness.ChatRequests.Count).IsEqualTo(0);
        using JsonDocument document = JsonDocument.Parse(response.Body);
        JsonElement error = document.RootElement.GetProperty("error");
        await Assert.That(error.GetProperty("message").GetString()).IsEqualTo("Invalid request payload");
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("invalid_request_error");
        await Assert.That(error.GetProperty("param").GetString()).IsEqualTo("openai.chat");
        JsonElement details = error.GetProperty("details");
        await Assert.That(details.GetArrayLength()).IsEqualTo(2);
        await Assert.That(details[0].GetProperty("path")[0].GetString()).IsEqualTo("model");
        await Assert.That(details[0].GetProperty("code").GetString()).IsEqualTo("too_small");
        await Assert.That(details[1].GetProperty("path")[0].GetString()).IsEqualTo("top_k");
        await Assert.That(details[1].GetProperty("code").GetString()).IsEqualTo("custom");
    }

    [Test, Timeout(10_000)]
    public async Task DuplicateKeysGiveTheBadRequestBodyByteForByte(CancellationToken ct)
    {
        await AssertBadRequestAsync("""{"model":"m","model":"m","messages":[{"role":"user","content":"x"}]}""", ct);
    }

    [Test, Timeout(10_000)]
    public async Task MalformedJsonGivesTheBadRequestBody(CancellationToken ct)
    {
        await AssertBadRequestAsync("not json", ct);
    }

    [Test, Timeout(10_000)]
    public async Task EmptyBodyGivesTheBadRequestBody(CancellationToken ct)
    {
        await AssertBadRequestAsync(string.Empty, ct);
    }

    [Test, Timeout(10_000)]
    public async Task InvalidUtf8GivesTheBadRequestBody(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        byte[] body = [.. "{\"model\":\"m\",\"messages\":[{\"role\":\"user\",\"content\":\""u8, 0xFF, .. "\"}]}"u8];
        ResponseResult response = await harness.ExecuteAsync(body, ct: ct);
        await Assert.That(response.StatusCode).IsEqualTo(400);
        await Assert.That(Encoding.UTF8.GetString(response.Body)).IsEqualTo("""{"error":{"message":"Bad Request","type":"invalid_request_error"}}""");
        await Assert.That(harness.ChatRequests.Count).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task MissingContentTypeGivesTheRootInvalidType(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        ResponseResult response = await harness.ExecuteAsync(DefaultRequestBody, contentType: null, ct: ct);
        await AssertRootInvalidTypeAsync(response, ct);
        await Assert.That(harness.ChatRequests.Count).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task TextPlainContentTypeGivesTheRootInvalidType(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        ResponseResult response = await harness.ExecuteAsync(DefaultRequestBody, contentType: "text/plain", ct: ct);
        await AssertRootInvalidTypeAsync(response, ct);
        await Assert.That(harness.ChatRequests.Count).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task FormContentTypeGivesTheRootInvalidType(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        ResponseResult response = await harness.ExecuteAsync(DefaultRequestBody, contentType: "application/x-www-form-urlencoded", ct: ct);
        await AssertRootInvalidTypeAsync(response, ct);
        await Assert.That(harness.ChatRequests.Count).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task JsonContentTypeWithParametersAndDifferentCaseIsAccepted(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        harness.EnqueueJson(DefaultResponseJson);
        ResponseResult piped = await harness.ExecuteAsync(DefaultRequestBody, contentType: "application/json; charset=utf-8", ct: ct);
        ResponseResult upper = await harness.ExecuteAsync(DefaultRequestBody, contentType: "Application/JSON", ct: ct);
        await Assert.That(piped.StatusCode).IsEqualTo(200);
        await Assert.That(upper.StatusCode).IsEqualTo(200);
        await Assert.That(harness.ChatRequests.Count).IsEqualTo(2);
    }

    [Test, Timeout(10_000)]
    public async Task LegacyFunctionMessageIsUpgradedAndCountsAsAToolTurn(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        harness.EnqueueJson(DefaultResponseJson);
        ResponseResult response = await harness.ExecuteAsync("""{"model":"m","messages":[{"role":"user","content":"x"},{"role":"assistant","content":null,"function_call":{"name":"f","arguments":"{}"}},{"role":"function","name":"f","content":"r"}]}""", ct: ct);

        await Assert.That(response.StatusCode).IsEqualTo(200);
        CapturedRequest captured = harness.ChatRequests.Single();
        await Assert.That(captured.BodyText.Contains("\"tool_calls\":[{\"id\":\"call_fn_1\"", StringComparison.Ordinal)).IsTrue().Because(captured.BodyText);
        await Assert.That(captured.BodyText.Contains("\"role\":\"tool\",\"tool_call_id\":\"call_fn_1\",\"content\":\"r\"", StringComparison.Ordinal)).IsTrue().Because(captured.BodyText);
        await Assert.That(captured.Header("X-Initiator")).IsEqualTo("agent");
    }

    [Test, Timeout(10_000)]
    public async Task LegacyFunctionsSatisfyNamedToolChoiceReference(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        harness.EnqueueJson(DefaultResponseJson);
        ResponseResult response = await harness.ExecuteAsync("""{"model":"m","messages":[{"role":"user","content":"x"}],"functions":[{"name":"f","parameters":{}}],"tool_choice":{"type":"function","function":{"name":"f"}}}""", ct: ct);

        await Assert.That(response.StatusCode).IsEqualTo(200);
        CapturedRequest captured = harness.ChatRequests.Single();
        await Assert.That(captured.BodyText).IsEqualTo("""{"model":"m","messages":[{"role":"user","content":"x"}],"tools":[{"type":"function","function":{"name":"f","parameters":{}},"copilot_cache_control":{"type":"ephemeral"}}],"tool_choice":{"type":"function","function":{"name":"f"}}}""");
        await Assert.That(captured.Header("X-Initiator")).IsEqualTo("user");
    }

    [Test, Timeout(10_000)]
    public async Task NonStreamResponseProjectsExtraKeysAndKeepsDeveloperRole(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        harness.EnqueueJson("""{"id":"x","object":"chat.completion","created":1,"model":"m","extra_root":1,"usage":{"total_tokens":3},"choices":[{"index":0,"finish_reason":"stop","logprobs":null,"message":{"role":"developer","content":"hi","reasoning_text":"think","tool_calls":null,"extra":1},"extra_choice":2}]}""");
        ResponseResult response = await harness.ExecuteAsync(DefaultRequestBody, ct: ct);

        await Assert.That(response.StatusCode).IsEqualTo(200);
        using JsonDocument document = JsonDocument.Parse(response.Body);
        JsonElement root = document.RootElement;
        await Assert.That(root.TryGetProperty("extra_root", out _)).IsFalse();
        JsonElement message = root.GetProperty("choices")[0].GetProperty("message");
        await Assert.That(message.GetProperty("role").GetString()).IsEqualTo("developer");
        await Assert.That(message.GetProperty("content").GetString()).IsEqualTo("hi");
        await Assert.That(message.TryGetProperty("reasoning_text", out _)).IsFalse();
        await Assert.That(message.TryGetProperty("tool_calls", out _)).IsFalse();
        await Assert.That(root.GetProperty("usage").GetProperty("total_tokens").GetInt32()).IsEqualTo(3);
    }

    [Test, Timeout(10_000)]
    public async Task NonStreamResponseKeepsAnEmptyToolCallsArray(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        harness.EnqueueJson("""{"id":"x","choices":[{"index":0,"message":{"role":"assistant","content":null,"tool_calls":[]}}]}""");
        ResponseResult response = await harness.ExecuteAsync(DefaultRequestBody, ct: ct);

        using JsonDocument document = JsonDocument.Parse(response.Body);
        JsonElement message = document.RootElement.GetProperty("choices")[0].GetProperty("message");
        await Assert.That(message.TryGetProperty("tool_calls", out JsonElement toolCalls)).IsTrue();
        await Assert.That(toolCalls.GetArrayLength()).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task NonStreamResponseNoOpKeepsUpstreamBytes(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        byte[] upstream = Encoding.UTF8.GetBytes("""{ "id" : "x", "object" : "chat.completion", "created" : 1, "model" : "m", "choices" : [ { "index" : 0, "finish_reason" : "stop", "logprobs" : null, "message" : { "role" : "assistant", "content" : "ok" } } ] }""");
        harness.EnqueueRaw(upstream, 200, "application/json");
        ResponseResult response = await harness.ExecuteAsync(DefaultRequestBody, ct: ct);

        await Assert.That(response.StatusCode).IsEqualTo(200);
        await Assert.That(response.Body.AsSpan().SequenceEqual(upstream)).IsTrue();
    }

    [Test, Timeout(10_000)]
    [Arguments("not json", "not valid JSON")]
    [Arguments("""{"id":"x"}""", "no choices")]
    [Arguments("""{"choices":null}""", "not an array")]
    [Arguments("""{"choices":[{}]}""", "has no message")]
    [Arguments("""{"choices":[{"message":null}]}""", "has no message")]
    public async Task NonStreamUnindexableBodyBecomes500TypeError(string upstream, string reasonPart, CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        harness.EnqueueJson(upstream);
        ResponseResult response = await harness.ExecuteAsync(DefaultRequestBody, ct: ct);

        await Assert.That(response.StatusCode).IsEqualTo(500);
        await Assert.That(response.ContentType).IsEqualTo("application/json");
        using JsonDocument document = JsonDocument.Parse(response.Body);
        JsonElement error = document.RootElement.GetProperty("error");
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("error");
        await Assert.That(error.GetProperty("message").GetString()!.Contains(reasonPart, StringComparison.Ordinal)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task StreamFalseWithSseBodyGives500TypeError(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        harness.EnqueueRaw(Encoding.UTF8.GetBytes("data: {\"id\":\"x\",\"choices\":[]}\n\n"), 200, "text/event-stream");
        ResponseResult response = await harness.ExecuteAsync("""{"model":"m","messages":[{"role":"user","content":"x"}],"stream":false}""", ct: ct);

        await Assert.That(response.StatusCode).IsEqualTo(500);
        await Assert.That(response.ContentType).IsEqualTo("application/json");
        using JsonDocument document = JsonDocument.Parse(response.Body);
        await Assert.That(document.RootElement.GetProperty("error").GetProperty("type").GetString()).IsEqualTo("error");
        await Assert.That(document.RootElement.GetProperty("error").GetProperty("message").GetString()).Contains("not valid JSON");
    }

    [Test, Timeout(10_000)]
    public async Task StreamTrueWithJsonBodyGivesEmptySseResponse(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        harness.EnqueueJson(DefaultResponseJson);
        ResponseResult response = await harness.ExecuteAsync("""{"model":"m","messages":[{"role":"user","content":"x"}],"stream":true}""", ct: ct);

        await Assert.That(response.StatusCode).IsEqualTo(200);
        await Assert.That(response.ContentType).IsEqualTo("text/event-stream");
        await Assert.That(response.Header("Cache-Control")).IsEqualTo("no-cache");
        await Assert.That(response.Body.Length).IsEqualTo(0);
        await Assert.That(harness.ChatRequests.Single().BodyText.Contains("\"stream_options\":{\"include_usage\":true}", StringComparison.Ordinal)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task StreamingImagePartWithExtraNullTextStreamsSse(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        const string sse = "data: {\"id\":\"x\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"ok\"},\"finish_reason\":null,\"logprobs\":null}]}\n\n";
        harness.EnqueueRaw(Encoding.UTF8.GetBytes(sse), 200, "text/event-stream");
        ResponseResult response = await harness.ExecuteAsync(
            """{"model":"m","messages":[{"role":"user","content":[{"type":"image_url","image_url":{"url":"http://x"},"text":null}]}],"stream":true}""",
            ct: ct);

        await Assert.That(response.StatusCode).IsEqualTo(200);
        await Assert.That(response.ContentType).IsEqualTo("text/event-stream");
        await Assert.That(response.Header("Cache-Control")).IsEqualTo("no-cache");
        await Assert.That(Encoding.UTF8.GetString(response.Body)).IsEqualTo(sse);
        CapturedRequest captured = harness.ChatRequests.Single();
        await Assert.That(captured.BodyText.Contains("\"stream_options\":{\"include_usage\":true}", StringComparison.Ordinal)).IsTrue();
        await Assert.That(captured.Header("copilot-vision-request")).IsEqualTo("true");
    }

    [Test, Timeout(10_000)]
    public async Task StreamFramesAreProjectedAndFramedLikeElysia(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        string input = "id: 7\nevent: message\n: comment\nretry: 5\ndata: {\"id\":\"x\",\"extra\":1,\"choices\":[{\"index\":0,\"delta\":{\"role\":\"developer\",\"content\":\"a\",\"reasoning_text\":\"r\",\"tool_calls\":null,\"extra\":2},\"finish_reason\":null,\"logprobs\":null}]}\n\ndata:\n\ndata: [DONE]\n\n";
        harness.EnqueueRaw(Encoding.UTF8.GetBytes(input), 200, "text/event-stream");
        ResponseResult response = await harness.ExecuteAsync("""{"model":"m","messages":[{"role":"user","content":"x"}],"stream":true}""", ct: ct);

        await Assert.That(response.StatusCode).IsEqualTo(200);
        await Assert.That(response.ContentType).IsEqualTo("text/event-stream");
        await Assert.That(response.Header("Cache-Control")).IsEqualTo("no-cache");
        const string expected = "id: 7\nevent: message\ndata: {\"id\":\"x\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"a\",\"reasoning_text\":\"r\",\"tool_calls\":null},\"finish_reason\":null,\"logprobs\":null}]}\n\ndata: [DONE]\n\n";
        await Assert.That(Encoding.UTF8.GetString(response.Body)).IsEqualTo(expected);
    }

    [Test, Timeout(10_000)]
    public async Task StreamMultiDataEventBecomesOneLine(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        string input = "data: {\"id\":\"x\",\ndata: \"choices\":[{\"index\":0,\"delta\":{\"content\":\"a\"},\"finish_reason\":null,\"logprobs\":null}]}\n\ndata: [DONE]\n\n";
        harness.EnqueueRaw(Encoding.UTF8.GetBytes(input), 200, "text/event-stream");
        ResponseResult response = await harness.ExecuteAsync("""{"model":"m","messages":[{"role":"user","content":"x"}],"stream":true}""", ct: ct);

        await Assert.That(Encoding.UTF8.GetString(response.Body)).IsEqualTo("data: {\"id\":\"x\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"a\"},\"finish_reason\":null,\"logprobs\":null}]}\n\ndata: [DONE]\n\n");
    }

    [Test, Timeout(10_000)]
    public async Task StreamUnprojectableFrameEndsTheResponseWithoutDone(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        const string first = "data: {\"id\":\"x\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"ok\"},\"finish_reason\":null,\"logprobs\":null}]}\n\n";
        string input = first + "data: not-json\n\ndata: {\"id\":\"y\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"after\"}}]}\n\ndata: [DONE]\n\n";
        harness.EnqueueRaw(Encoding.UTF8.GetBytes(input), 200, "text/event-stream");
        ResponseResult response = await harness.ExecuteAsync("""{"model":"m","messages":[{"role":"user","content":"x"}],"stream":true}""", ct: ct);

        await Assert.That(response.StatusCode).IsEqualTo(200);
        await Assert.That(Encoding.UTF8.GetString(response.Body)).IsEqualTo(first);
    }

    [Test, Timeout(10_000)]
    public async Task StreamNoOpFramesKeepTheS2Bytes(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        byte[] upstream = await File.ReadAllBytesAsync(Path.Combine(HostFixture.ScenariosDirectory(), "s2", "response.sse"), ct);
        harness.EnqueueRaw(upstream, 200, "text/event-stream");
        byte[] request = await File.ReadAllBytesAsync(Path.Combine(HostFixture.ScenariosDirectory(), "s2", "request.json"), ct);
        ResponseResult response = await harness.ExecuteAsync(request, ct: ct);

        await Assert.That(response.StatusCode).IsEqualTo(200);
        await Assert.That(response.Body.AsSpan().SequenceEqual(upstream)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task UpstreamErrorBodyPassesThroughWithDiagnosticHeaders(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        var headers = new (string Name, string Value)[]
        {
            ("retry-after", "7"),
            ("x-request-id", "upstream-request"),
            ("x-github-request-id", "github-request"),
            ("x-ratelimit-remaining", "0"),
        };
        harness.EnqueueRaw(Encoding.UTF8.GetBytes("""{"error":{"message":"upstream","type":"upstream_error"}}"""), 429, "application/json", headers);
        ResponseResult response = await harness.ExecuteAsync(DefaultRequestBody, ct: ct);

        await Assert.That(response.StatusCode).IsEqualTo(429);
        await Assert.That(Encoding.UTF8.GetString(response.Body)).IsEqualTo("""{"error":{"message":"upstream","type":"upstream_error"}}""");
        await Assert.That(response.Header("x-request-id")).IsEqualTo(string.Empty);
        await Assert.That(response.Header("x-request-id")).IsNotEqualTo("upstream-request");
        foreach ((string name, string value) in headers)
        {
            if (name == "x-request-id")
            {
                continue;
            }

            await Assert.That(response.Header(name)).IsEqualTo(value);
        }
    }

    [Test, Timeout(10_000)]
    public async Task ConnectionFailureBecomes500TypeError(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        harness.OnChat = (_, _) => throw new HttpRequestException("Connection refused (test)");
        ResponseResult response = await harness.ExecuteAsync(DefaultRequestBody, ct: ct);

        await Assert.That(response.StatusCode).IsEqualTo(500);
        using JsonDocument document = JsonDocument.Parse(response.Body);
        JsonElement error = document.RootElement.GetProperty("error");
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("error");
        await Assert.That(error.GetProperty("message").GetString()).Contains("Connection refused");
    }

    [Test, Timeout(10_000)]
    public async Task UnauthorizedReplayReusesBytesAndInteractionIdWithANewRequestId(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        harness.EnqueueRaw(Array.Empty<byte>(), 401, "application/json");
        harness.EnqueueJson(DefaultResponseJson);
        ResponseResult response = await harness.ExecuteAsync(DefaultRequestBody, ct: ct);

        await Assert.That(response.StatusCode).IsEqualTo(200);
        await Assert.That(harness.ChatRequests.Count).IsEqualTo(2);
        CapturedRequest first = harness.ChatRequests[0];
        CapturedRequest second = harness.ChatRequests[1];
        await Assert.That(first.Body.AsSpan().SequenceEqual(second.Body)).IsTrue();
        await Assert.That(first.Header("X-Interaction-Id")).IsEqualTo(second.Header("X-Interaction-Id"));
        await Assert.That(first.Header("x-request-id")).IsNotEqualTo(second.Header("x-request-id"));
        await Assert.That(first.Header("Authorization")).IsEqualTo("Bearer initial-token");
        await Assert.That(second.Header("Authorization")).IsEqualTo("Bearer refreshed-token");
    }

    [Test, Timeout(10_000)]
    public async Task ClientInteractionHeadersAreForwarded(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        harness.EnqueueJson(DefaultResponseJson);
        var headers = new (string Name, string Value)[]
        {
            ("x-interaction-type", "weird"),
            ("x-agent-task-id", "T"),
            ("x-parent-agent-id", "P"),
            ("x-client-session-id", "CS"),
            ("x-interaction-id", "IID"),
            ("x-client-machine-id", "MID"),
        };
        ResponseResult response = await harness.ExecuteAsync(DefaultRequestBody, headers: headers, ct: ct);

        await Assert.That(response.StatusCode).IsEqualTo(200);
        CapturedRequest captured = harness.ChatRequests.Single();
        foreach ((string name, string value) in headers)
        {
            await Assert.That(captured.Header(name)).IsEqualTo(value).Because(name);
        }

        await Assert.That(captured.Header("X-Initiator")).IsEqualTo("user");
    }

    [Test, Timeout(10_000)]
    public async Task EmptyInteractionTypeSuppressesTheHeaderAndUsesInference(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        harness.EnqueueJson(DefaultResponseJson);
        ResponseResult response = await harness.ExecuteAsync(
            DefaultRequestBody,
            headers: [("x-interaction-type", "")],
            ct: ct);

        await Assert.That(response.StatusCode).IsEqualTo(200);
        CapturedRequest captured = harness.ChatRequests.Single();
        await Assert.That(captured.HasHeader("X-Interaction-Type")).IsFalse();
        await Assert.That(captured.Header("X-Initiator")).IsEqualTo("user");
    }

    [Test, Timeout(10_000)]
    public async Task SubagentMarkerSetsHeadersAndStripsTheMessage(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        harness.EnqueueJson(DefaultResponseJson);
        string request = """{"model":"m","messages":[{"role":"user","content":"hello <system-reminder>__SUBAGENT_MARKER__{\"session_id\":\"s1\",\"agent_id\":\"a1\"}</system-reminder> world"}]}""";
        ResponseResult response = await harness.ExecuteAsync(request, ct: ct);

        await Assert.That(response.StatusCode).IsEqualTo(200);
        CapturedRequest captured = harness.ChatRequests.Single();
        await Assert.That(captured.Header("X-Initiator")).IsEqualTo("agent");
        await Assert.That(captured.Header("X-Interaction-Type")).IsEqualTo("conversation-subagent");
        await Assert.That(captured.Header("X-Agent-Task-Id")).IsEqualTo("a1");
        await Assert.That(captured.Header("X-Client-Session-Id")).IsEqualTo("s1");
        using JsonDocument capturedDocument = JsonDocument.Parse(captured.Body);
        await Assert.That(capturedDocument.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()).IsEqualTo("hello\nworld");
    }

    [Test, Timeout(10_000)]
    public async Task VisionHeaderIsSetForAnImagePartAndAbsentForText(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        harness.EnqueueJson(DefaultResponseJson);
        await harness.ExecuteAsync("""{"model":"m","messages":[{"role":"user","content":[{"type":"text","text":"look"},{"type":"image_url","image_url":{"url":"http://x"}}]}]}""", ct: ct);
        await harness.ExecuteAsync(DefaultRequestBody, ct: ct);

        await Assert.That(harness.ChatRequests[0].Header("copilot-vision-request")).IsEqualTo("true");
        await Assert.That(harness.ChatRequests[1].HasHeader("copilot-vision-request")).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FreshInteractionIdIsSentOnEveryRequest(CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        harness.EnqueueJson(DefaultResponseJson);
        harness.EnqueueJson(DefaultResponseJson);
        await harness.ExecuteAsync(DefaultRequestBody, ct: ct);
        await harness.ExecuteAsync(DefaultRequestBody, ct: ct);
        string first = harness.ChatRequests[0].Header("X-Interaction-Id");
        string second = harness.ChatRequests[1].Header("X-Interaction-Id");
        await Assert.That(first).IsNotEqualTo(second);
    }

    private static async Task AssertBadRequestAsync(string bodyText, CancellationToken ct)
    {
        await using Harness harness = await Harness.CreateAsync(ct);
        ResponseResult response = await harness.ExecuteAsync(bodyText, ct: ct);
        await Assert.That(response.StatusCode).IsEqualTo(400);
        await Assert.That(Encoding.UTF8.GetString(response.Body)).IsEqualTo("""{"error":{"message":"Bad Request","type":"invalid_request_error"}}""");
        await Assert.That(harness.ChatRequests.Count).IsEqualTo(0);
    }

    private static async Task AssertRootInvalidTypeAsync(ResponseResult response, CancellationToken ct)
    {
        await Assert.That(response.StatusCode).IsEqualTo(400);
        using JsonDocument document = JsonDocument.Parse(response.Body);
        JsonElement error = document.RootElement.GetProperty("error");
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("invalid_request_error");
        JsonElement details = error.GetProperty("details");
        await Assert.That(details.GetArrayLength()).IsEqualTo(1);
        await Assert.That(details[0].GetProperty("path").GetArrayLength()).IsEqualTo(0);
        await Assert.That(details[0].GetProperty("code").GetString()).IsEqualTo("invalid_type");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private sealed record ResponseResult(int StatusCode, string ContentType, byte[] Body, Dictionary<string, string> Headers)
    {
        public string Header(string name) => Headers.TryGetValue(name, out string? value) ? value : string.Empty;
    }

    private sealed record CapturedRequest(string Path, byte[] Body, Dictionary<string, string> Headers)
    {
        public string BodyText => Encoding.UTF8.GetString(Body);

        public string Header(string name) => Headers.TryGetValue(name, out string? value) ? value : string.Empty;

        public bool HasHeader(string name) => Headers.ContainsKey(name);
    }

    private sealed record QueuedResponse(int Status, byte[] Body, string? ContentType, (string Name, string Value)[] Headers);

    private sealed class Harness : IHttpClientFactory, IUpstreamBearerSource, IAsyncDisposable
    {
        private const string ModelsJson = """
            {"data":[
              {"id":"claude-opus-5.5","vendor":"Anthropic","name":"Claude Opus 5.5","supported_endpoints":["/chat/completions","/v1/messages","/responses"],"capabilities":{"limits":{"max_output_tokens":32000}}},
              {"id":"image-only","vendor":"test","name":"Image Only","supported_endpoints":["/v1/images/generations"]}
            ]}
            """;
        private readonly Queue<QueuedResponse> _responses = new();
        private readonly RouterHandler _router;
        private string _token = "initial-token";
        private int _refreshes;

        private Harness()
        {
            _router = new RouterHandler(this);
        }

        public List<CapturedRequest> ChatRequests { get; } = [];

        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? OnChat { get; set; }

        public int RefreshCalls => _refreshes;

        public static async Task<Harness> CreateAsync(CancellationToken ct)
        {
            var harness = new Harness();
            var dispatcher = new UpstreamDispatcher(
                harness, CopilotHeaders.FallbackEditorVersion, new FakeTimeProvider(),
                recovery: new UpstreamRecoveryOptions(maxRetries: 0));
            var catalog = new ModelCatalog(dispatcher, harness);
            await catalog.InitializeAsync(ct);
            var accessor = HostRuntimeFixture.Accessor(harness, catalog, dispatcher);
            harness.Handler = new ChatCompletionsHandler(new GenerativePipelineRunner(accessor, new ModelResolver(accessor)));
            return harness;
        }

        public ChatCompletionsHandler Handler { get; private set; } = null!;

        public HttpClient CreateClient(string name) => new(_router, disposeHandler: false);

        public string? CurrentToken => _token;

        public ValueTask<UpstreamBearer> GetBearerAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(new UpstreamBearer(new Uri("https://copilot.api.test/"), _token, DateTimeOffset.UtcNow.AddHours(1)));

        public ValueTask<UpstreamBearer?> RefreshAfterUnauthorizedAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Exchange(ref _refreshes, 1) == 0)
            {
                _token = "refreshed-token";
                return ValueTask.FromResult<UpstreamBearer?>(new UpstreamBearer(new Uri("https://copilot.api.test/"), _token, DateTimeOffset.UtcNow.AddHours(1)));
            }

            return ValueTask.FromResult<UpstreamBearer?>(null);
        }

        public void EnqueueJson(string json) => EnqueueRaw(Encoding.UTF8.GetBytes(json), 200, "application/json");

        public void EnqueueRaw(byte[] body, int status, string? contentType, (string Name, string Value)[]? headers = null) =>
            _responses.Enqueue(new QueuedResponse(status, body, contentType, headers ?? []));

        public async Task<ResponseResult> ExecuteAsync(
            string body,
            string? contentType = "application/json",
            (string Name, string Value)[]? headers = null,
            CancellationToken ct = default) =>
            await ExecuteAsync(Encoding.UTF8.GetBytes(body), contentType, headers, ct);

        public async Task<ResponseResult> ExecuteAsync(
            byte[] body,
            string? contentType = "application/json",
            (string Name, string Value)[]? headers = null,
            CancellationToken ct = default)
        {
            var context = new DefaultHttpContext();
            context.Request.Method = "POST";
            context.Request.Path = "/chat/completions";
            if (contentType is not null)
            {
                context.Request.ContentType = contentType;
            }

            foreach ((string name, string value) in headers ?? [])
            {
                context.Request.Headers[name] = value;
            }

            context.Request.Body = new MemoryStream(body);
            context.Response.Body = new MemoryStream();
            await Handler.HandleAsync(context);
            var responseHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach ((string name, Microsoft.Extensions.Primitives.StringValues values) in context.Response.Headers)
            {
                responseHeaders[name] = values.ToString();
            }

            return new ResponseResult(
                context.Response.StatusCode,
                context.Response.ContentType ?? string.Empty,
                ((MemoryStream)context.Response.Body).ToArray(),
                responseHeaders);
        }

        public async ValueTask DisposeAsync()
        {
            _router.Dispose();
            await Task.CompletedTask;
        }

        private sealed class RouterHandler(Harness harness) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string path = request.RequestUri?.AbsolutePath ?? string.Empty;
                if (string.Equals(path, "/models", StringComparison.Ordinal))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(ModelsJson, Encoding.UTF8, "application/json"),
                    };
                }

                byte[] body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach ((string name, IEnumerable<string> values) in request.Headers)
                {
                    headers[name] = string.Join(",", values);
                }

                if (request.Content is not null)
                {
                    foreach ((string name, IEnumerable<string> values) in request.Content.Headers)
                    {
                        headers[name] = string.Join(",", values);
                    }
                }

                harness.ChatRequests.Add(new CapturedRequest(path, body, headers));
                if (harness.OnChat is not null)
                {
                    return await harness.OnChat(request, cancellationToken);
                }

                if (!harness._responses.TryDequeue(out QueuedResponse? queued))
                {
                    queued = new QueuedResponse(200, Encoding.UTF8.GetBytes(DefaultResponseJson), "application/json", []);
                }

                var response = new HttpResponseMessage((HttpStatusCode)queued.Status)
                {
                    Content = new ByteArrayContent(queued.Body),
                };
                if (queued.ContentType is not null)
                {
                    response.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(queued.ContentType);
                }

                foreach ((string name, string value) in queued.Headers)
                {
                    response.Headers.TryAddWithoutValidation(name, value);
                }

                return response;
            }
        }
    }
}
