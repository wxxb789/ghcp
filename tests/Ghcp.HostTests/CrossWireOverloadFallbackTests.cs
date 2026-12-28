using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.Wire;
using Ghcp.MockUpstream;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using static Ghcp.HostTests.RecoveryRouteProbe;

namespace Ghcp.HostTests;

public sealed class CrossWireOverloadFallbackTests
{
    private const string Models = """
        {"data":[
          {"id":"gpt-4.1","supported_endpoints":["/chat/completions","/responses"],"capabilities":{"supports":{"tool_calls":true,"parallel_tool_calls":true,"streaming":true,"vision":true,"reasoning_effort":["low","high"],"adaptive_thinking":true,"structured_outputs":true},"limits":{"max_output_tokens":32000}}},
          {"id":"claude-opus-5.5","vendor":"Anthropic","supported_endpoints":["/v1/messages"],"capabilities":{"supports":{"tool_calls":true,"parallel_tool_calls":true,"streaming":true,"vision":true,"adaptive_thinking":true,"structured_outputs":true},"limits":{"max_output_tokens":32000}}},
          {"id":"claude-sonnet-4.5","vendor":"Anthropic","supported_endpoints":["/v1/messages"],"capabilities":{"supports":{"tool_calls":true,"streaming":true,"structured_outputs":true},"limits":{"max_output_tokens":8000}}},
          {"id":"claude-sonnet-5","vendor":"Anthropic","supported_endpoints":["/chat/completions"],"capabilities":{"supports":{"tool_calls":true,"parallel_tool_calls":true,"streaming":true,"vision":true,"adaptive_thinking":true,"structured_outputs":true},"limits":{"max_output_tokens":32000}}},
          {"id":"thin-responses","supported_endpoints":["/responses"],"capabilities":{"supports":{"streaming":false,"structured_outputs":false,"vision":false,"tool_calls":false}}},
          {"id":"responses-stream","supported_endpoints":["/responses"],"capabilities":{"supports":{"tool_calls":true,"parallel_tool_calls":true,"streaming":true,"vision":true,"reasoning_effort":["low","high"],"adaptive_thinking":true,"structured_outputs":true},"limits":{"max_output_tokens":32000}}}
        ]}
        """;

    private const string ChatJson = """{"id":"completion","object":"chat.completion","created":1765939200,"model":"stale","choices":[{"index":0,"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}],"usage":{"prompt_tokens":3,"completion_tokens":2,"total_tokens":5}}""";
    private const string MessagesJson = """{"id":"msg","type":"message","role":"assistant","model":"stale","content":[{"type":"text","text":"ok"}],"stop_reason":"end_turn","stop_sequence":null,"usage":{"input_tokens":3,"output_tokens":2}}""";
    private const string ResponsesJson = """{"id":"resp_fallback","object":"response","status":"completed","model":"stale","output":[{"type":"message","role":"assistant","content":[{"type":"output_text","text":"ok"}]}],"usage":{"input_tokens":3,"output_tokens":2}}""";

    private const string ChatUpstreamSse =
        "data: {\"id\":\"completion\",\"object\":\"chat.completion.chunk\",\"model\":\"stale\",\"choices\":[{\"index\":0,\"delta\":{\"role\":\"assistant\",\"content\":\"ok\"},\"finish_reason\":null}]}\n\n"
        + "data: {\"id\":\"completion\",\"object\":\"chat.completion.chunk\",\"model\":\"stale\",\"choices\":[{\"index\":0,\"delta\":{},\"finish_reason\":\"stop\"}]}\n\n"
        + "data: [DONE]\n\n";

    private const string ResponsesUpstreamSse =
        "event: response.created\n"
        + "data: {\"type\":\"response.created\",\"response\":{\"id\":\"resp_1\",\"object\":\"response\",\"model\":\"stale\",\"status\":\"in_progress\",\"output\":[]}}\n\n"
        + "event: response.output_item.added\n"
        + "data: {\"type\":\"response.output_item.added\",\"output_index\":0,\"item\":{\"id\":\"msg_1\",\"type\":\"message\",\"role\":\"assistant\",\"status\":\"completed\",\"content\":[{\"type\":\"output_text\",\"text\":\"\"}]}}\n\n"
        + "event: response.output_text.delta\n"
        + "data: {\"type\":\"response.output_text.delta\",\"output_index\":0,\"content_index\":0,\"delta\":\"ok\"}\n\n"
        + "event: response.output_item.done\n"
        + "data: {\"type\":\"response.output_item.done\",\"output_index\":0,\"item\":{\"id\":\"msg_1\",\"type\":\"message\",\"role\":\"assistant\",\"status\":\"completed\",\"content\":[{\"type\":\"output_text\",\"text\":\"ok\"}]}}\n\n"
        + "event: response.completed\n"
        + "data: {\"type\":\"response.completed\",\"response\":{\"id\":\"resp_1\",\"object\":\"response\",\"model\":\"stale\",\"status\":\"completed\",\"output\":[{\"id\":\"msg_1\",\"type\":\"message\",\"role\":\"assistant\",\"status\":\"completed\",\"content\":[{\"type\":\"output_text\",\"text\":\"ok\"}]}]}}\n\n";

    private static string Model(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("model").GetString()!;
    }

    private static string ModelOfFrame(string data)
    {
        using JsonDocument document = JsonDocument.Parse(data);
        JsonElement root = document.RootElement;
        if (root.TryGetProperty("message", out JsonElement message) && message.ValueKind == JsonValueKind.Object)
        {
            root = message;
        }
        else if (root.TryGetProperty("response", out JsonElement response) && response.ValueKind == JsonValueKind.Object)
        {
            root = response;
        }

        return root.GetProperty("model").GetString()!;
    }

    private static async Task AssertChatJsonAsync(HttpResponseMessage response, string target, CancellationToken ct)
    {
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        string output = await response.Content.ReadAsStringAsync(ct);
        await Assert.That(Model(output)).IsEqualTo(target);
    }

    private static async Task AssertMessagesJsonAsync(HttpResponseMessage response, string target, CancellationToken ct)
    {
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        string output = await response.Content.ReadAsStringAsync(ct);
        await Assert.That(Model(output)).IsEqualTo(target);
    }

    private static string RequestBodyFor(string route, string model, string extra = "") => route switch
    {
        ChatPath => Chat(model, extra),
        MessagesPath => Messages(model, extra),
        ResponsesPath => Responses(model, extra),
        _ => throw new ArgumentException($"Unknown route {route}", nameof(route)),
    };

    private static async Task AssertCrossWireAsync(
        string sourceRoute,
        string sourceModel,
        string targetModel,
        string targetRoute,
        string targetBody,
        string responseRoute,
        string clientModel,
        string clientExtra,
        CancellationToken ct)
    {
        using var capture = new Capture();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: Clock(),
            jitter: static () => 0,
            upstreamQueueMaxRetries: 0,
            modelsBody: Models,
            captureDirectory: capture.DirectoryPath,
            overloadFallbacks: Fallback(sourceModel, targetModel));
        app.Control.SetScript(WirePath(sourceRoute), Capacity(retryAfter: null));
        app.Control.SetScript(WirePath(targetRoute), new MockScriptStep(Body: targetBody));
        using HttpResponseMessage response = await PostAsync(
            app,
            responseRoute,
            ct,
            RequestBodyFor(responseRoute, clientModel, clientExtra));
        if (responseRoute == ChatPath)
        {
            await AssertChatJsonAsync(response, targetModel, ct);
        }
        else if (responseRoute == MessagesPath)
        {
            await AssertMessagesJsonAsync(response, targetModel, ct);
        }
        else
        {
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            string output = await response.Content.ReadAsStringAsync(ct);
            await Assert.That(Model(output)).IsEqualTo(targetModel);
        }

        List<Call> sourceCalls = capture.At(WirePath(sourceRoute));
        await Assert.That(sourceCalls.Count).IsEqualTo(1);
        await Assert.That(Model(sourceCalls[0].Body)).IsEqualTo(sourceModel);
        List<Call> targetCalls = capture.At(WirePath(targetRoute));
        await Assert.That(targetCalls.Count).IsEqualTo(1);
        await Assert.That(Model(targetCalls[0].Body)).IsEqualTo(targetModel);
        await Assert.That(app.Control.GetPathCount(WirePath(sourceRoute))).IsEqualTo(1);
        await Assert.That(app.Control.GetPathCount(WirePath(targetRoute))).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task ChatSourceFallsBackToResponsesTarget(CancellationToken ct)
    {
        using var capture = new Capture();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: Clock(),
            jitter: static () => 0,
            upstreamQueueMaxRetries: 0,
            modelsBody: Models,
            captureDirectory: capture.DirectoryPath,
            overloadFallbacks: Fallback(Source, "thin-responses"));
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(retryAfter: null));
        app.Control.SetScript(MockEndpointMap.ResponsesPath, new MockScriptStep(Body: ResponsesJson));
        using HttpResponseMessage response = await PostAsync(app, ChatPath, ct, Chat(Source));
        await AssertChatJsonAsync(response, "thin-responses", ct);
        List<Call> sourceCalls = capture.At(MockEndpointMap.ChatPath);
        await Assert.That(sourceCalls.Count).IsEqualTo(1);
        await Assert.That(Model(sourceCalls[0].Body)).IsEqualTo(Source);
        List<Call> targetCalls = capture.At(MockEndpointMap.ResponsesPath);
        await Assert.That(targetCalls.Count).IsEqualTo(1);
        await Assert.That(Model(targetCalls[0].Body)).IsEqualTo("thin-responses");
        using JsonDocument translated = JsonDocument.Parse(targetCalls[0].Body);
        await Assert.That(translated.RootElement.TryGetProperty("input", out _)).IsTrue();
        await Assert.That(translated.RootElement.TryGetProperty("messages", out _)).IsFalse();
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.MessagesPath)).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task ChatSourceFallsBackToMessagesTarget(CancellationToken ct)
    {
        using var capture = new Capture();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: Clock(),
            jitter: static () => 0,
            upstreamQueueMaxRetries: 0,
            modelsBody: Models,
            captureDirectory: capture.DirectoryPath,
            overloadFallbacks: Fallback(Source, "claude-sonnet-4.5"));
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(retryAfter: null));
        app.Control.SetScript(MockEndpointMap.MessagesPath, new MockScriptStep(Body: MessagesJson));
        using HttpResponseMessage response = await PostAsync(app, ChatPath, ct, Chat(Source));
        await AssertChatJsonAsync(response, "claude-sonnet-4.5", ct);
        List<Call> sourceCalls = capture.At(MockEndpointMap.ChatPath);
        await Assert.That(sourceCalls.Count).IsEqualTo(1);
        await Assert.That(Model(sourceCalls[0].Body)).IsEqualTo(Source);
        List<Call> targetCalls = capture.At(MockEndpointMap.MessagesPath);
        await Assert.That(targetCalls.Count).IsEqualTo(1);
        await Assert.That(Model(targetCalls[0].Body)).IsEqualTo("claude-sonnet-4.5");
        using JsonDocument translated = JsonDocument.Parse(targetCalls[0].Body);
        await Assert.That(translated.RootElement.TryGetProperty("messages", out _)).IsTrue();
        await Assert.That(translated.RootElement.TryGetProperty("max_tokens", out _)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task ChatToResponsesStreamingDisclosesAndCompletes(CancellationToken ct)
    {
        using var capture = new Capture();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: Clock(),
            jitter: static () => 0,
            upstreamQueueMaxRetries: 0,
            modelsBody: Models,
            captureDirectory: capture.DirectoryPath,
            overloadFallbacks: Fallback(Source, "responses-stream"));
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(retryAfter: null));
        app.Control.SetScript(
            MockEndpointMap.ResponsesPath,
            new MockScriptStep(
                Headers: Headers("Content-Type", "text/event-stream"),
                Body: ResponsesUpstreamSse));
        using HttpResponseMessage response = await PostAsync(app, ChatPath, ct, Chat(Source, ",\"stream\":true"));
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        string output = await response.Content.ReadAsStringAsync(ct);
        await Assert.That(output.Contains("data: [DONE]\n\n", StringComparison.Ordinal)).IsTrue();
        ResponsesParitySupport.ParsedSse parsed = ResponsesParitySupport.ParseSse(output);
        await Assert.That(parsed.Complete).IsTrue();
        string[] models = parsed.Events
            .Where(static frame => frame.Data.Contains("\"model\"", StringComparison.Ordinal))
            .Select(static frame => ModelOfFrame(frame.Data))
            .ToArray();
        await Assert.That(models.Length).IsGreaterThan(0);
        await Assert.That(models.All(static model => model == "responses-stream")).IsTrue();
        await Assert.That(capture.At(MockEndpointMap.ChatPath).Count).IsEqualTo(1);
        await Assert.That(capture.At(MockEndpointMap.ResponsesPath).Count).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task MessagesSourceFallsBackToResponsesTarget(CancellationToken ct)
    {
        await AssertCrossWireAsync(
            MessagesPath,
            MessagesSource,
            "thin-responses",
            ResponsesPath,
            ResponsesJson,
            MessagesPath,
            MessagesSource,
            "",
            ct);
    }

    [Test, Timeout(10_000)]
    public async Task MessagesToResponsesStreamingDisclosesAndCompletes(CancellationToken ct)
    {
        using var capture = new Capture();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: Clock(),
            jitter: static () => 0,
            upstreamQueueMaxRetries: 0,
            modelsBody: Models,
            captureDirectory: capture.DirectoryPath,
            overloadFallbacks: Fallback(MessagesSource, "responses-stream"));
        app.Control.SetScript(MockEndpointMap.MessagesPath, Capacity(retryAfter: null));
        app.Control.SetScript(
            MockEndpointMap.ResponsesPath,
            new MockScriptStep(
                Headers: Headers("Content-Type", "text/event-stream"),
                Body: ResponsesUpstreamSse));
        using HttpResponseMessage response = await PostAsync(
            app,
            MessagesPath,
            ct,
            Messages(MessagesSource, ",\"stream\":true"));
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        string output = await response.Content.ReadAsStringAsync(ct);
        ResponsesParitySupport.ParsedSse parsed = ResponsesParitySupport.ParseSse(output);
        await Assert.That(parsed.Complete).IsTrue();
        string[] events = parsed.Events.Select(static frame => frame.Event ?? string.Empty).ToArray();
        await Assert.That(events.Contains("message_start")).IsTrue();
        await Assert.That(events.Contains("message_stop")).IsTrue();
        string start = parsed.Events.Single(static frame => frame.Event == "message_start").Data;
        await Assert.That(ModelOfFrame(start)).IsEqualTo("responses-stream");
        await Assert.That(events[^1]).IsEqualTo("message_stop");
        await Assert.That(capture.At(MockEndpointMap.MessagesPath).Count).IsEqualTo(1);
        await Assert.That(capture.At(MockEndpointMap.ResponsesPath).Count).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task TranslatedMessagesSourceFallsBackToResponsesTarget(CancellationToken ct)
    {
        await AssertCrossWireAsync(
            ChatPath,
            TranslatedMessagesSource,
            "thin-responses",
            ResponsesPath,
            ResponsesJson,
            MessagesPath,
            TranslatedMessagesSource,
            "",
            ct);
    }

    [Test, Timeout(10_000)]
    public async Task MessagesToChatStreamingDisclosesAndCompletes(CancellationToken ct)
    {
        using var capture = new Capture();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: Clock(),
            jitter: static () => 0,
            upstreamQueueMaxRetries: 0,
            modelsBody: Models,
            captureDirectory: capture.DirectoryPath,
            overloadFallbacks: Fallback(MessagesSource, "claude-sonnet-5"));
        app.Control.SetScript(MockEndpointMap.MessagesPath, Capacity(retryAfter: null));
        app.Control.SetScript(
            MockEndpointMap.ChatPath,
            new MockScriptStep(
                Headers: Headers("Content-Type", "text/event-stream"),
                Body: ChatUpstreamSse));
        using HttpResponseMessage response = await PostAsync(
            app,
            MessagesPath,
            ct,
            Messages(MessagesSource, ",\"stream\":true"));
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        string output = await response.Content.ReadAsStringAsync(ct);
        ResponsesParitySupport.ParsedSse parsed = ResponsesParitySupport.ParseSse(output);
        await Assert.That(parsed.Complete).IsTrue();
        string[] events = parsed.Events.Select(static frame => frame.Event ?? string.Empty).ToArray();
        await Assert.That(events.Contains("message_start")).IsTrue();
        await Assert.That(events.Contains("message_stop")).IsTrue();
        string start = parsed.Events.Single(static frame => frame.Event == "message_start").Data;
        await Assert.That(ModelOfFrame(start)).IsEqualTo("claude-sonnet-5");
        await Assert.That(events[^1]).IsEqualTo("message_stop");
        await Assert.That(capture.At(MockEndpointMap.MessagesPath).Count).IsEqualTo(1);
        await Assert.That(capture.At(MockEndpointMap.ChatPath).Count).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task ResponsesSourceFallsBackToMessagesTarget(CancellationToken ct)
    {
        await AssertCrossWireAsync(
            ResponsesPath,
            Source,
            "claude-sonnet-4.5",
            MessagesPath,
            MessagesJson,
            ResponsesPath,
            Source,
            ",\"store\":false",
            ct);
    }

    [Test, Timeout(10_000)]
    public async Task ResponsesSourceFallsBackToChatBridge(CancellationToken ct)
    {
        using var capture = new Capture();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: Clock(),
            jitter: static () => 0,
            upstreamQueueMaxRetries: 0,
            modelsBody: Models,
            captureDirectory: capture.DirectoryPath,
            overloadFallbacks: Fallback(Source, "claude-sonnet-5"),
            responsesChatCompletionsFallback: true);
        app.Control.SetScript(MockEndpointMap.ResponsesPath, Capacity(retryAfter: null));
        app.Control.SetScript(MockEndpointMap.ChatPath, new MockScriptStep(Body: ChatJson));
        using HttpResponseMessage response = await PostAsync(
            app,
            ResponsesPath,
            ct,
            Responses(Source, ",\"store\":false"));
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        string output = await response.Content.ReadAsStringAsync(ct);
        await Assert.That(Model(output)).IsEqualTo("claude-sonnet-5");
        List<Call> sourceCalls = capture.At(MockEndpointMap.ResponsesPath);
        await Assert.That(sourceCalls.Count).IsEqualTo(1);
        await Assert.That(Model(sourceCalls[0].Body)).IsEqualTo(Source);
        List<Call> targetCalls = capture.At(MockEndpointMap.ChatPath);
        await Assert.That(targetCalls.Count).IsEqualTo(1);
        await Assert.That(Model(targetCalls[0].Body)).IsEqualTo("claude-sonnet-5");
    }

    [Test, Timeout(10_000)]
    public async Task ReachOffKeepsChatSourceOnChatPassthrough(CancellationToken ct)
    {
        using var capture = new Capture();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: Clock(),
            jitter: static () => 0,
            upstreamQueueMaxRetries: 0,
            modelsBody: Models,
            captureDirectory: capture.DirectoryPath,
            overloadFallbacks: Fallback(Source, "thin-responses"),
            crossWireReach: false);
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(retryAfter: null), new MockScriptStep(Body: ChatJson));
        using HttpResponseMessage response = await PostAsync(app, ChatPath, ct, Chat(Source));
        await AssertChatJsonAsync(response, "thin-responses", ct);
        List<Call> calls = capture.At(MockEndpointMap.ChatPath);
        await Assert.That(calls.Count).IsEqualTo(2);
        await Assert.That(calls.Select(static call => Model(call.Body)).SequenceEqual([Source, "thin-responses"])).IsTrue();
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ResponsesPath)).IsEqualTo(0);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.MessagesPath)).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task ReachOffRejectsResponsesToMessagesTarget(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: Clock(),
            jitter: static () => 0,
            upstreamQueueMaxRetries: 0,
            modelsBody: Models,
            overloadFallbacks: Fallback(Source, "claude-sonnet-4.5"),
            crossWireReach: false);
        app.Control.SetScript(MockEndpointMap.ResponsesPath, Capacity(retryAfter: null));
        using HttpResponseMessage response = await PostAsync(app, ResponsesPath, ct, Responses(Source));
        await Assert.That((int)response.StatusCode).IsEqualTo(529);
        string output = await response.Content.ReadAsStringAsync(ct);
        using JsonDocument document = JsonDocument.Parse(output);
        await Assert.That(document.RootElement.GetProperty("error").GetProperty("type").GetString())
            .IsEqualTo("overloaded_error");
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ResponsesPath)).IsEqualTo(1);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.MessagesPath)).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task CrossWireFallbackUsesSingleDispatchWithoutNewRetryAllowance(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        using var retryCapture = new Capture();
        await using (TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            jitter: static () => 0,
            upstreamQueueMaxRetries: 2,
            modelsBody: Models,
            captureDirectory: retryCapture.DirectoryPath,
            overloadFallbacks: Fallback(Source, "thin-responses")))
        {
            app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(), Capacity(), Capacity());
            app.Control.SetScript(
                MockEndpointMap.ResponsesPath,
                Capacity(message: "target busy"),
                new MockScriptStep(Body: ResponsesJson));
            long checkpoint = clock.TimerSequence;
            Task<HttpResponseMessage> pending = PostAsync(app, ChatPath, ct, Chat(Source));
            long after = await AdvanceZeroRetriesAsync(clock, checkpoint, ct, retries: 2);
            Task<long> timer = clock.WaitForNextTimerAsync(TimeSpan.Zero, after);
            Task first = await Task.WhenAny(pending, timer);
            if (ReferenceEquals(first, timer))
            {
                _ = await timer;
                clock.Advance(TimeSpan.Zero);
            }

            using HttpResponseMessage response = await pending.WaitAsync(ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(529);
            string output = await response.Content.ReadAsStringAsync(ct);
            using JsonDocument document = JsonDocument.Parse(output);
            await Assert.That(document.RootElement.GetProperty("error").GetProperty("message").GetString())
                .IsEqualTo("target busy");
            await Assert.That(retryCapture.At(MockEndpointMap.ChatPath).Count).IsEqualTo(3);
            await Assert.That(retryCapture.At(MockEndpointMap.ResponsesPath).Count).IsEqualTo(1);
        }

        ObservingFakeTimeProvider clock2 = Clock();
        using var capture = new Capture();
        await using TestApp success = await HostFixture.StartAsync(
            timeProvider: clock2,
            jitter: static () => 0,
            upstreamQueueMaxRetries: 0,
            modelsBody: Models,
            captureDirectory: capture.DirectoryPath,
            overloadFallbacks: Fallback(Source, "responses-stream"));
        MockScriptGate targetGate = success.Control.ScriptGate("cross-wire-fallback");
        success.Control.SetScript(MockEndpointMap.ChatPath, Capacity(retryAfter: null));
        success.Control.SetScript(
            MockEndpointMap.ResponsesPath,
            new MockScriptStep(Body: ResponsesJson, Gate: "cross-wire-fallback"));
        byte[] pristine = Encoding.UTF8.GetBytes(Chat(Source));
        var context = new DefaultHttpContext { RequestAborted = ct };
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(pristine);
        await using var body = new MemoryStream();
        context.Response.Body = body;
        GenerativePipelineRunner runner = success.Services.GetRequiredService<GenerativePipelineRunner>();
        RequestBufferLease? lease = null;
        async ValueTask<RequestBufferLease> ReadLease(PipeReader reader, CancellationToken token)
        {
            lease = await RequestBufferLease.ReadAsync(reader, token);
            return lease;
        }

        Task<PatchOutcome?> handling = runner.ExecuteAsync(
            context, ClientProtocol.OpenAiChat, ReadLease, ct);
        try
        {
            await targetGate.Entered.WaitAsync(ct);
            await Assert.That(lease).IsNotNull();
            await Assert.That(lease!.Memory.Span.SequenceEqual(pristine)).IsTrue();
            await Assert.That(capture.At(MockEndpointMap.ResponsesPath).Count).IsEqualTo(1);
        }
        finally
        {
            targetGate.Release();
        }

        PatchOutcome? outcome = await handling.WaitAsync(ct);
        await Assert.That(outcome).IsNotNull();
        await Assert.That(outcome!.OverloadFallback).IsEqualTo(new OverloadFallback(Source, "responses-stream"));
        await Assert.That(outcome.ModelTrace.Count).IsGreaterThanOrEqualTo(1);
        ModelTraceStep last = outcome.ModelTrace[^1];
        await Assert.That(last.Tag).IsEqualTo(ModelTraceTag.OverloadFallback);
        await Assert.That(last.TagText).IsEqualTo("OVERLOAD_FALLBACK");
        await Assert.That(last.From).IsEqualTo(Source);
        await Assert.That(last.To).IsEqualTo("responses-stream");
        await Assert.That(() => lease!.Memory).Throws<ObjectDisposedException>();
        string responseBody = Encoding.UTF8.GetString(body.ToArray());
        await Assert.That(Model(responseBody)).IsEqualTo("responses-stream");
    }
}
