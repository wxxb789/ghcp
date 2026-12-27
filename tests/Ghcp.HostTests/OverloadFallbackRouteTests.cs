using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.UpstreamAdmission;
using Ghcp.Features.UpstreamRecovery;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.Wire;
using Ghcp.MockUpstream;
using Ghcp.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using static Ghcp.HostTests.RecoveryRouteProbe;

namespace Ghcp.HostTests;

public sealed class OverloadFallbackRouteTests
{
    private const string ChatJson = """{"id":"completion","object":"chat.completion","model":"stale","choices":[{"index":0,"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}]}""";
    private const string MessagesJson = """{"id":"msg","type":"message","role":"assistant","model":"stale","content":[{"type":"text","text":"ok"}],"stop_reason":"end_turn","stop_sequence":null,"usage":{"input_tokens":3,"output_tokens":2}}""";
    private const string ResponsesJson = """{"id":"resp_fallback","object":"response","status":"completed","model":"stale","output":[]}""";

    [Test, Timeout(10_000)]
    [Arguments(ChatPath, false)]
    [Arguments(ChatPath, true)]
    [Arguments(MessagesPath, false)]
    [Arguments(MessagesPath, true)]
    [Arguments(ResponsesPath, false)]
    [Arguments(ResponsesPath, true)]
    public async Task RetryThenFallbackReencodesAndDisclosesServedModel(string route, bool stream, CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        using var capture = new Capture();
        bool anthropic = route == MessagesPath;
        string source = anthropic ? MessagesSource : Source;
        string target = anthropic ? MessagesTarget : Target;
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, jitter: static () => 0,
            captureDirectory: capture.DirectoryPath, modelsBody: Catalog, overloadFallbacks: Fallback(source, target));
        string wire = WirePath(route);
        MockScriptStep success = stream ? new MockScriptStep(Headers: Headers("Content-Type", "text/event-stream"), Body: StreamFor(route))
            : new MockScriptStep(Body: route == ChatPath ? ChatJson : anthropic ? MessagesJson : ResponsesJson);
        app.Control.SetScript(wire, Capacity(), Capacity(), success);
        string extra = stream ? ",\"stream\":true" : string.Empty;
        if (route == ChatPath)
        {
            extra += ",\"max_tokens\":123";
        }

        long checkpoint = clock.TimerSequence;
        Task<HttpResponseMessage> pending = PostAsync(app, route, ct, BodyFor(route, extra));
        await AdvanceZeroRetriesAsync(clock, checkpoint, ct);
        using HttpResponseMessage response = await pending.WaitAsync(ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        string output = await response.Content.ReadAsStringAsync(ct);
        if (stream)
        {
            ResponsesParitySupport.ParsedSse actualFrames = ResponsesParitySupport.ParseSse(output);
            ResponsesParitySupport.ParsedSse expectedFrames = ResponsesParitySupport.ParseSse(StreamFor(route));
            await Assert.That(actualFrames.Complete).IsTrue();
            await Assert.That(actualFrames.Events.Select(static frame => frame.Event)
                .SequenceEqual(expectedFrames.Events.Select(static frame => frame.Event))).IsTrue();
            string[] models = actualFrames.Events
                .Where(static frame => frame.Data.Contains("\"model\"", StringComparison.Ordinal))
                .Select(frame => ModelOfFrame(frame.Data, route)).ToArray();
            await Assert.That(models.Length).IsEqualTo(route == ChatPath ? 2 : 1);
            await Assert.That(models.All(model => model == target)).IsTrue();
            string unchanged = route switch
            {
                ChatPath => "data: [DONE]\n\n",
                MessagesPath => "event: message_stop\ndata: {\"type\":\"message_stop\"}\n\n",
                _ => "event: response.output_text.delta\ndata: {\"type\":\"response.output_text.delta\",\"delta\":\"ok\"}\n\n",
            };
            await Assert.That(output.Contains(unchanged, StringComparison.Ordinal)).IsTrue();
        }
        else
        {
            await Assert.That(Model(output)).IsEqualTo(target);
        }

        List<Call> calls = capture.At(wire);
        await Assert.That(calls.Select(static call => Model(call.Body)).SequenceEqual([source, source, target])).IsTrue();
        await Assert.That(calls[1]).IsEqualTo(calls[0]);
        await Assert.That(Guid.TryParse(calls[2].RequestId, out _)).IsTrue();
        await Assert.That(calls[2].RequestId).IsNotEqualTo(calls[1].RequestId);
        for (int index = 0; index < calls.Count; index++)
        {
            using JsonDocument sent = JsonDocument.Parse(calls[index].Body);
            JsonElement root = sent.RootElement;
            if (route == ChatPath)
            {
                await Assert.That(root.TryGetProperty("max_tokens", out _)).IsFalse();
                await Assert.That(root.GetProperty("max_completion_tokens").GetInt32()).IsEqualTo(123);
            }
            else if (anthropic)
            {
                await Assert.That(root.GetProperty("max_tokens").GetInt32()).IsEqualTo(index == 2 ? 8000 : 20_000);
            }
        }
    }

    public static IEnumerable<(string Route, string? Key, string? Candidate, string Extra)> Rejections()
    {
        yield return (ChatPath, null, null, "");
        yield return (ChatPath, Source, Source, "");
        yield return (ChatPath, Source, "not-a-catalog-model", "");
        yield return (ChatPath, "gpt-4-1", Target, "");
        yield return (ChatPath, Source, "gpt-4-1-mini", "");
        yield return (ChatPath, Source, "thin-responses", ",\"parallel_tool_calls\":true");
        yield return (ChatPath, Source, "thin-responses", ",\"stream\":true");
        yield return (ChatPath, Source, "thin-responses", ",\"reasoning_effort\":null");
        yield return (ChatPath, Source, "thin-responses", ",\"thinking_budget\":2000");
        yield return (ChatPath, Source, "thin-responses", ",\"response_format\":{\"type\":\"json_object\"}");
        yield return (ChatPath, Source, "thin-responses", ",\"tools\":[{\"type\":\"function\",\"function\":{\"name\":\"lookup\",\"parameters\":{\"type\":\"object\"}}}]");
        yield return (ChatPath, Source, "thin-responses", "vision");
        yield return (MessagesPath, MessagesSource, MessagesTarget, ",\"thinking\":{\"type\":\"enabled\",\"budget_tokens\":1024}");
        yield return (MessagesPath, MessagesSource, MessagesTarget, ",\"thinking\":{\"type\":\"adaptive\"}");
        yield return (MessagesPath, MessagesSource, MessagesTarget, ",\"tools\":[{\"name\":\"lookup\",\"input_schema\":{\"type\":\"object\"}}]");
        yield return (MessagesPath, MessagesSource, MessagesTarget, "vision");
        yield return (ResponsesPath, Source, "chat-only", "");
        yield return (ResponsesPath, Source, "thin-responses", ",\"stream\":true");
        yield return (ResponsesPath, Source, "thin-responses", ",\"text\":{\"format\":{\"type\":\"json_object\"}}");
        yield return (ResponsesPath, Source, "thin-responses", ",\"reasoning\":{\"effort\":\"high\"}");
        yield return (ResponsesPath, Source, "thin-responses", ",\"tools\":[{\"type\":\"function\",\"name\":\"lookup\",\"parameters\":{\"type\":\"object\"}}]");
        yield return (ResponsesPath, Source, "thin-responses", "vision");
    }

    [Test, MethodDataSource(nameof(Rejections)), Timeout(10_000)]
    public async Task RejectedCandidateDoesNotReplaceSourceError(string route, string? key, string? candidate, string extra, CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(timeProvider: Clock(), jitter: static () => 0,
            upstreamQueueMaxRetries: 0, modelsBody: Catalog, overloadFallbacks: key is null ? null : Fallback(key, candidate!));
        app.Control.SetScript(WirePath(route), Capacity(retryAfter: "7"));
        string body = extra == "vision" ? VisionRequest(route) : route == ChatPath ? Chat("gpt-4-1", extra) : BodyFor(route, extra);
        using HttpResponseMessage response = await PostAsync(app, route, ct, body);
        await ErrorAsync(response, 529, "overloaded_error", "source busy", ct, anthropic: route == MessagesPath, retryAfter: "7");
        await Assert.That(app.Control.GetPathCount(WirePath(route))).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task DashSpelledRequestUsesResolvedKeyAndChatDoesNotCheckEndpoints(CancellationToken ct)
    {
        using var capture = new Capture();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: Clock(), jitter: static () => 0,
            upstreamQueueMaxRetries: 0, modelsBody: Catalog, captureDirectory: capture.DirectoryPath,
            overloadFallbacks: Fallback(Source, "thin-responses"));
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity());
        app.Control.SetScript(MockEndpointMap.ResponsesPath, new MockScriptStep(Body: ResponsesJson));
        using HttpResponseMessage response = await PostAsync(app, ChatPath, ct, Chat("gpt-4-1", ",\"tools\":[],\"reasoning_effort\":\"none\""));
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(Model(await response.Content.ReadAsStringAsync(ct))).IsEqualTo("thin-responses");
        List<Call> sourceCalls = capture.At(MockEndpointMap.ChatPath);
        await Assert.That(sourceCalls.Count).IsEqualTo(1);
        await Assert.That(Model(sourceCalls[0].Body)).IsEqualTo(Source);
        List<Call> targetCalls = capture.At(MockEndpointMap.ResponsesPath);
        await Assert.That(targetCalls.Count).IsEqualTo(1);
        await Assert.That(Model(targetCalls[0].Body)).IsEqualTo("thin-responses");
        using JsonDocument translated = JsonDocument.Parse(targetCalls[0].Body);
        await Assert.That(translated.RootElement.TryGetProperty("input", out _)).IsTrue();
        await Assert.That(translated.RootElement.TryGetProperty("messages", out _)).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MessagesChatOnlyTargetFallsBackToTranslatedChat(CancellationToken ct)
    {
        using var capture = new Capture();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: Clock(), jitter: static () => 0,
            upstreamQueueMaxRetries: 0, modelsBody: Catalog, captureDirectory: capture.DirectoryPath,
            overloadFallbacks: Fallback(MessagesSource, "chat-only"));
        app.Control.SetScript(MockEndpointMap.MessagesPath, Capacity());
        app.Control.SetScript(MockEndpointMap.ChatPath, new MockScriptStep(Body: ChatJson));
        using HttpResponseMessage response = await PostAsync(app, MessagesPath, ct, Messages());
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(Model(await response.Content.ReadAsStringAsync(ct))).IsEqualTo("chat-only");
        List<Call> sourceCalls = capture.At(MockEndpointMap.MessagesPath);
        await Assert.That(sourceCalls.Count).IsEqualTo(1);
        await Assert.That(Model(sourceCalls[0].Body)).IsEqualTo(MessagesSource);
        List<Call> targetCalls = capture.At(MockEndpointMap.ChatPath);
        await Assert.That(targetCalls.Count).IsEqualTo(1);
        await Assert.That(Model(targetCalls[0].Body)).IsEqualTo("chat-only");
    }

    [Test, Timeout(10_000)]
    public async Task MessagesUnroutableTargetFallsBackToTranslatedChat(CancellationToken ct)
    {
        using var capture = new Capture();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: Clock(), jitter: static () => 0,
            upstreamQueueMaxRetries: 0, modelsBody: Catalog, captureDirectory: capture.DirectoryPath,
            overloadFallbacks: Fallback(MessagesSource, "unroutable"));
        app.Control.SetScript(MockEndpointMap.MessagesPath, Capacity());
        app.Control.SetScript(MockEndpointMap.ChatPath, new MockScriptStep(Body: ChatJson));
        using HttpResponseMessage response = await PostAsync(app, MessagesPath, ct, Messages());
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(Model(await response.Content.ReadAsStringAsync(ct))).IsEqualTo("unroutable");
        List<Call> sourceCalls = capture.At(MockEndpointMap.MessagesPath);
        await Assert.That(sourceCalls.Count).IsEqualTo(1);
        await Assert.That(Model(sourceCalls[0].Body)).IsEqualTo(MessagesSource);
        List<Call> targetCalls = capture.At(MockEndpointMap.ChatPath);
        await Assert.That(targetCalls.Count).IsEqualTo(1);
        await Assert.That(Model(targetCalls[0].Body)).IsEqualTo("unroutable");
    }

    [Test, Timeout(10_000)]
    public async Task FallbackFailureIsTerminalAndDoesNotHopAgain(CancellationToken ct)
    {
        using var capture = new Capture();
        OverloadFallbackMap map = new([new(Source, Target), new(Target, "chat-only")]);
        await using TestApp app = await HostFixture.StartAsync(timeProvider: Clock(), jitter: static () => 0,
            upstreamQueueMaxRetries: 2, modelsBody: Catalog, captureDirectory: capture.DirectoryPath, overloadFallbacks: map);
        // A server minimum that exceeds the budget commits immediately while two retry slots remain.
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(retryAfter: "120"), Capacity(message: "target busy"),
            new MockScriptStep(Body: ChatJson));
        using HttpResponseMessage response = await PostAsync(app, ChatPath, ct);
        await ErrorAsync(response, 529, "overloaded_error", "target busy", ct, retryAfter: "0");
        List<Call> calls = capture.At(MockEndpointMap.ChatPath);
        await Assert.That(calls.Count).IsEqualTo(2);
        await Assert.That(Model(calls[1].Body)).IsEqualTo(Target);
    }

    [Test, Timeout(10_000)]
    public async Task LocalBackoffEqualToTheRemainingBudgetNeverPostsTheFallback(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, jitter: static () => 1,
            upstreamRecoveryBudgetSeconds: 1, upstreamQueueBaseDelaySeconds: 5, upstreamQueueMaxRetries: 1,
            modelsBody: Catalog, overloadFallbacks: Fallback());
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(retryAfter: null), new MockScriptStep(Body: ChatJson));
        long checkpoint = clock.TimerSequence;
        Task<HttpResponseMessage> pending = PostAsync(app, ChatPath, ct);
        // The jittered local backoff is clamped to the remaining budget, so equality waits the whole
        // budget out: the absolute deadline ends the request there with the local capacity error of
        // the source status, and the configured fallback model is never dispatched.
        await clock.WaitForTimerAsync(TimeSpan.FromSeconds(1), checkpoint).WaitAsync(ct);
        clock.Advance(TimeSpan.FromSeconds(1));

        using HttpResponseMessage response = await pending.WaitAsync(ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(529);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task AccountRateLimitDoesNotFallBack(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, jitter: static () => 0,
            modelsBody: Catalog, overloadFallbacks: Fallback());
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(429), Capacity(429), new MockScriptStep(Body: ChatJson));
        long checkpoint = clock.TimerSequence;
        Task<HttpResponseMessage> pending = PostAsync(app, ChatPath, ct);
        await AdvanceZeroRetriesAsync(clock, checkpoint, ct);
        using HttpResponseMessage response = await pending.WaitAsync(ct);
        await ErrorAsync(response, 429, "rate_limit_error", "source busy", ct, retryAfter: "0");
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(2);
    }

    [Test, Timeout(10_000)]
    public async Task CooledSourceBypassesOnlySourceAndUsesEligibleFallback(CancellationToken ct)
    {
        using var capture = new Capture();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: Clock(), jitter: static () => 0,
            upstreamQueueMaxRetries: 0, modelsBody: Catalog, captureDirectory: capture.DirectoryPath, overloadFallbacks: Fallback());
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(retryAfter: "30"), new MockScriptStep(Body: ChatJson),
            new MockScriptStep(Body: ChatJson));
        using HttpResponseMessage initial = await PostAsync(app, ChatPath, ct);
        await Assert.That(Model(await initial.Content.ReadAsStringAsync(ct))).IsEqualTo(Target);
        using HttpResponseMessage duringCooldown = await PostAsync(app, ChatPath, ct);
        await Assert.That((int)duringCooldown.StatusCode).IsEqualTo(200);
        await Assert.That(Model(await duringCooldown.Content.ReadAsStringAsync(ct))).IsEqualTo(Target);
        List<Call> calls = capture.At(MockEndpointMap.ChatPath);
        await Assert.That(calls.Count).IsEqualTo(3);
        await Assert.That(calls.Select(static call => Model(call.Body)).SequenceEqual([Source, Target, Target])).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task CooledTargetDoesNotReplaceSourceErrorOrItsSynthesizedHeader(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(timeProvider: Clock(), jitter: static () => 0.5001,
            upstreamQueueMaxRetries: 0, modelsBody: Catalog, overloadFallbacks: Fallback());
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(message: "target already busy", retryAfter: "30"),
            Capacity(retryAfter: null), new MockScriptStep(Body: ChatJson));
        using HttpResponseMessage initial = await PostAsync(app, ChatPath, ct, Chat(Target));
        await ErrorAsync(initial, 529, "overloaded_error", "target already busy", ct, retryAfter: "30");
        using HttpResponseMessage response = await PostAsync(app, ChatPath, ct);
        await ErrorAsync(response, 529, "overloaded_error", "source busy", ct, retryAfter: "1");
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(2);
    }

    [Test, Timeout(10_000)]
    [Arguments(false)]
    [Arguments(true)]
    public async Task CooledSourceWithoutUsableFallbackWaitsThenDispatchesOnce(bool imageOnlyFallback, CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        var queued = new AdmissionSignal(static e => e.Kind == AdmissionEventKind.Queued && e.EffectiveModel == Source);
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, jitter: static () => 0,
            upstreamQueueMaxRetries: 0, modelsBody: Catalog, overloadFallbacks: imageOnlyFallback ? Fallback(Source, "image-only") : null,
            configureBuilder: builder =>
                builder.Services.AddSingleton<IUpstreamAdmissionObserver>(queued));
        UpstreamAdmissionQueue queue = app.Services.GetRequiredService<UpstreamAdmissionQueue>();
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(retryAfter: "30"), new MockScriptStep(Body: ChatJson));
        using HttpResponseMessage initial = await PostAsync(app, ChatPath, ct);
        await ErrorAsync(initial, 529, "overloaded_error", "source busy", ct, retryAfter: "30");
        Task<HttpResponseMessage> waiting = PostAsync(app, ChatPath, ct);
        await queued.Event.WaitAsync(ct);
        // Snapshot takes the queue lock, so the coalesced wake is armed before the clock advances.
        await Assert.That(queue.Snapshot().Pending).IsEqualTo(1);
        clock.Advance(TimeSpan.FromMilliseconds(29_999));
        await Assert.That(queue.Snapshot().Pending).IsEqualTo(1);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(1);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        using HttpResponseMessage response = await waiting.WaitAsync(ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(2);
    }

    [Test, Timeout(10_000)]
    [Arguments(false)]
    [Arguments(true)]
    public async Task FallbackReadmissionCooldownPreservesSourceUnlessClientAborts(bool abortOnRejection, CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        using var abort = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var rejected = new AdmissionSignal(e =>
        {
            if (e.Kind != AdmissionEventKind.Rejected || e.EffectiveModel != Target)
            {
                return false;
            }

            if (abortOnRejection)
            {
                abort.Cancel();
            }

            return true;
        });
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog,
            upstreamQueueMaxRetries: 0, overloadFallbacks: Fallback(), configureBuilder: builder =>
                builder.Services.AddSingleton<IUpstreamAdmissionObserver>(rejected));
        MockScriptGate refresh = app.Control.ScriptGate("fallback-refresh");
        app.Control.SetScript(MockEndpointMap.TokenPath, new MockScriptStep(Gate: "fallback-refresh"));
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(retryAfter: "7"), Capacity(401), new MockScriptStep(Body: ChatJson));
        Task<HttpResponseMessage>? request = null;
        Task<PatchOutcome?>? execution = null;
        if (abortOnRejection)
        {
            GenerativePipelineRunner runner = app.Services.GetRequiredService<GenerativePipelineRunner>();
            var context = new DefaultHttpContext { RequestAborted = abort.Token };
            context.Request.ContentType = "application/json";
            context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(Chat()));
            execution = runner.ExecuteAsync(context, ClientProtocol.OpenAiChat, abort.Token);
        }
        else
        {
            request = PostAsync(app, ChatPath, ct);
        }

        try
        {
            await refresh.Entered.WaitAsync(ct);
            var queue = app.Services.GetRequiredService<UpstreamAdmissionQueue>();
            queue.InstallCooldown(CooldownScope.Model, Target, TimeSpan.FromSeconds(30));
        }
        finally
        {
            refresh.Release();
        }

        await rejected.Event.WaitAsync(ct);
        if (execution is not null)
        {
            var cancellation = await Assert.ThrowsAsync<OperationCanceledException>(() => execution.WaitAsync(ct));
            await Assert.That(cancellation!.CancellationToken).IsEqualTo(abort.Token);
        }
        else
        {
            using HttpResponseMessage response = await request!.WaitAsync(ct);
            await ErrorAsync(response, 529, "overloaded_error", "source busy", ct, retryAfter: "7");
        }

        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(2);
    }

    [Test, Timeout(10_000)]
    [Arguments(false)]
    [Arguments(true)]
    public async Task FallbackFetchSharesOriginalDeadline(bool recoveryBudget, CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, jitter: static () => 0.5,
            modelsBody: Catalog, overloadFallbacks: Fallback(), upstreamTimeoutSeconds: recoveryBudget ? 1800 : 3,
            upstreamRecoveryBudgetSeconds: recoveryBudget ? 3 : 60);
        MockScriptGate fallback = app.Control.ScriptGate("fallback-fetch");
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(retryAfter: null), Capacity(), new MockScriptStep(Gate: "fallback-fetch"));
        long checkpoint = clock.TimerSequence;
        Task<HttpResponseMessage> pending = PostAsync(app, ChatPath, ct);
        try
        {
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(1), checkpoint).WaitAsync(ct);
            clock.Advance(TimeSpan.FromSeconds(1));
            await fallback.Entered.WaitAsync(ct);
            clock.Advance(TimeSpan.FromSeconds(2));
            using HttpResponseMessage response = await pending.WaitAsync(ct);
            await ErrorAsync(response, 504, "timeout_error", recoveryBudget ? BudgetMessage : TimeoutMessage, ct);
            await fallback.Cancelled.WaitAsync(ct);
            await Assert.That(app.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(3);
        }
        finally
        {
            fallback.Release();
        }
    }

    [Test, Timeout(10_000)]
    public async Task HandlerCanPoisonPristineBytesOnlyAfterFallbackHasConsumedThem(CancellationToken ct)
    {
        using var capture = new Capture();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: Clock(), jitter: static () => 0,
            modelsBody: Catalog, captureDirectory: capture.DirectoryPath, overloadFallbacks: Fallback(MessagesSource, MessagesTarget),
            upstreamQueueMaxRetries: 0);
        MockScriptGate fallback = app.Control.ScriptGate("fallback-awaiting-response");
        app.Control.SetScript(MockEndpointMap.MessagesPath, Capacity(), new MockScriptStep(Body: MessagesJson, Gate: "fallback-awaiting-response"));
        byte[] pristine = Encoding.UTF8.GetBytes(Messages(extra: ",\"metadata\":{\"user_id\":\"held-until-return\"}"));
        var context = new DefaultHttpContext { RequestAborted = ct };
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(pristine);
        await using var body = new MemoryStream();
        context.Response.Body = body;
        GenerativePipelineRunner runner = app.Services.GetRequiredService<GenerativePipelineRunner>();
        Task handling = ExecuteThenPoisonAsync();
        try
        {
            await fallback.Entered.WaitAsync(ct);
            List<Call> calls = capture.At(MockEndpointMap.MessagesPath);
            await Assert.That(calls.Count).IsEqualTo(2);
            using JsonDocument sent = JsonDocument.Parse(calls[1].Body);
            await Assert.That(sent.RootElement.GetProperty("max_tokens").GetInt32()).IsEqualTo(8000);
            await Assert.That(sent.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()).IsEqualTo("hello");
        }
        finally
        {
            fallback.Release();
        }

        await handling.WaitAsync(ct);
        await Assert.That(Model(Encoding.UTF8.GetString(body.ToArray()))).IsEqualTo(MessagesTarget);

        async Task ExecuteThenPoisonAsync()
        {
            await runner.ExecuteAsync(context, ClientProtocol.AnthropicMessages, ct);
            pristine.AsSpan().Fill(0xFF);
        }
    }

    [Test, Timeout(10_000)]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TranslatedMessagesFallbackDisclosesTargetAndKeepsLeaseAlive(bool stream, CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        using var capture = new Capture();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, jitter: static () => 0,
            upstreamQueueMaxRetries: 0, modelsBody: Catalog, captureDirectory: capture.DirectoryPath,
            overloadFallbacks: Fallback(TranslatedMessagesSource, TranslatedMessagesTarget));
        MockScriptGate fallback = app.Control.ScriptGate("translated-fallback");
        MockScriptStep success = stream
            ? new MockScriptStep(Headers: Headers("Content-Type", "text/event-stream"),
                Body: StreamFor(ChatPath), Gate: "translated-fallback")
            : new MockScriptStep(Body: ChatJson, Gate: "translated-fallback");
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(retryAfter: null), success);
        string extra = stream ? ",\"stream\":true" : string.Empty;
        byte[] pristine = Encoding.UTF8.GetBytes(Messages(TranslatedMessagesSource, extra));
        var context = new DefaultHttpContext { RequestAborted = ct };
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(pristine);
        await using var body = new MemoryStream();
        context.Response.Body = body;
        GenerativePipelineRunner runner = app.Services.GetRequiredService<GenerativePipelineRunner>();
        RequestBufferLease? lease = null;
        async ValueTask<RequestBufferLease> ReadLease(PipeReader reader, CancellationToken token)
        {
            lease = await RequestBufferLease.ReadAsync(reader, token);
            return lease;
        }

        Task<PatchOutcome?> handling = runner.ExecuteAsync(
            context, ClientProtocol.AnthropicMessages, ReadLease, ct);
        try
        {
            await fallback.Entered.WaitAsync(ct);
            await Assert.That(lease).IsNotNull();
            await Assert.That(lease!.Memory.Length).IsEqualTo(pristine.Length);
            await Assert.That(app.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(2);
        }
        finally
        {
            fallback.Release();
        }

        PatchOutcome? outcome = await handling.WaitAsync(ct);
        await Assert.That(outcome).IsNotNull();
        await Assert.That(outcome!.OverloadFallback)
            .IsEqualTo(new OverloadFallback(TranslatedMessagesSource, TranslatedMessagesTarget));
        await Assert.That(() => lease!.Memory).Throws<ObjectDisposedException>();
        List<Call> calls = capture.At(MockEndpointMap.ChatPath);
        await Assert.That(calls.Count).IsEqualTo(2);
        await Assert.That(Model(calls[0].Body)).IsEqualTo(TranslatedMessagesSource);
        await Assert.That(Model(calls[1].Body)).IsEqualTo(TranslatedMessagesTarget);
        string output = Encoding.UTF8.GetString(body.ToArray());
        if (stream)
        {
            ResponsesParitySupport.ParsedSse frames = ResponsesParitySupport.ParseSse(output);
            await Assert.That(frames.Complete).IsTrue();
            string start = frames.Events.Single(frame => frame.Event == "message_start").Data;
            using JsonDocument payload = JsonDocument.Parse(start);
            await Assert.That(payload.RootElement.GetProperty("message").GetProperty("model").GetString())
                .IsEqualTo(TranslatedMessagesTarget);
        }
        else
        {
            using JsonDocument payload = JsonDocument.Parse(output);
            await Assert.That(payload.RootElement.GetProperty("model").GetString())
                .IsEqualTo(TranslatedMessagesTarget);
            await Assert.That(payload.RootElement.GetProperty("content")[0].GetProperty("text").GetString())
                .IsEqualTo("ok");
        }
    }

    [Test, Timeout(10_000)]
    public async Task RateLimitAndManualGuardStillAllowGuardedChatFallback(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        using var capture = new Capture();
        var console = new ApproveOnceConsole();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, jitter: static () => 0,
            upstreamQueueMaxRetries: 0, modelsBody: Catalog, captureDirectory: capture.DirectoryPath,
            overloadFallbacks: Fallback(), rateLimitSeconds: 30, manual: true,
            configureBuilder: builder => builder.Services.AddSingleton<IApprovalConsole>(console));
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(retryAfter: null), new MockScriptStep(Body: ChatJson));
        using HttpResponseMessage response = await PostAsync(app, ChatPath, ct,
            Chat(extra: ",\"tools\":[],\"reasoning_effort\":\"high\",\"response_format\":{\"type\":\"json_object\"}"));
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(Model(await response.Content.ReadAsStringAsync(ct))).IsEqualTo(Target);
        await Assert.That(console.Prompts.SequenceEqual(["Accept incoming request? (Y/n)"])).IsTrue();
        List<Call> calls = capture.At(MockEndpointMap.ChatPath);
        await Assert.That(calls.Select(static call => Model(call.Body)).SequenceEqual([Source, Target])).IsTrue();

        using HttpResponseMessage limited = await PostAsync(app, ChatPath, ct);
        await ErrorAsync(limited, 429, "rate_limit_error", "Rate limit exceeded", ct);
        await Assert.That(console.Prompts.Count).IsEqualTo(1);
    }

    private static string Model(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("model").GetString()!;
    }

    private static string ModelOfFrame(string json, string route)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        if (route != ChatPath)
        {
            root = root.GetProperty(route == MessagesPath ? "message" : "response");
        }

        return root.GetProperty("model").GetString()!;
    }

    private static string VisionRequest(string route) => route switch
    {
        ChatPath => """{"model":"gpt-4.1","messages":[{"role":"user","content":[{"type":"image_url","image_url":{"url":"data:image/png;base64,AAAA"}}]}]}""",
        MessagesPath => """{"model":"claude-opus-5.5","max_tokens":1000,"messages":[{"role":"user","content":[{"type":"image","source":{"type":"base64","media_type":"image/png","data":"AAAA"}}]}]}""",
        _ => """{"model":"gpt-4.1","input":[{"role":"user","content":[{"type":"input_image","image_url":"data:image/png;base64,AAAA","detail":"auto"}]}]}""",
    };

    private static string StreamFor(string route) => route switch
    {
        ChatPath => "data: {\"id\":\"completion\",\"object\":\"chat.completion.chunk\",\"model\":\"stale\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"ok\"}}]}\n\n"
            + "data: {\"id\":\"completion\",\"object\":\"chat.completion.chunk\",\"model\":\"stale\",\"choices\":[{\"index\":0,\"delta\":{},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n",
        MessagesPath => "event: message_start\ndata: {\"type\":\"message_start\",\"message\": " + MessagesJson + "}\n\n"
            + "event: message_stop\ndata: {\"type\":\"message_stop\"}\n\n",
        _ => "event: response.completed\ndata: {\"type\":\"response.completed\",\"response\":" + ResponsesJson + "}\n\n"
            + "event: response.output_text.delta\ndata: {\"type\":\"response.output_text.delta\",\"delta\":\"ok\"}\n\n",
    };

    private sealed class ApproveOnceConsole : IApprovalConsole, IApprovalPrompt
    {
        internal List<string> Prompts { get; } = [];

        public IApprovalPrompt OpenPrompt() => this;

        public bool Prompt(string text)
        {
            Prompts.Add(text);
            return true;
        }

        public ValueTask<ApprovalInput> ReadAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(ApprovalInput.Key(ConsoleKey.Y, 'y'));
        }

        public void Dispose() { }
    }
}
