using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.RequestActivity;
using Ghcp.Features.RequestCorrelation;
using Ghcp.Features.WireSelection;
using Ghcp.MockUpstream;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using static Ghcp.HostTests.RecoveryRouteProbe;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class RequestActivityRouteTests
{
    private const string ChatJson = """{"id":"completion","object":"chat.completion","model":"served","choices":[{"index":0,"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}]}""";
    private const string FailedResponseSse = "event: response.failed\ndata: {\"type\":\"response.failed\",\"response\":{\"id\":\"resp_fail\",\"status\":\"failed\",\"error\":{\"message\":\"boom\"}}}\n\n";
    private const string CreatedOnlySse = "event: response.created\ndata: {\"type\":\"response.created\",\"response\":{\"id\":\"resp_eof\"}}\n\n";

    private static RequestActivityStore Store(TestApp app) => app.Services.GetRequiredService<RequestActivityStore>();

    private static async Task<ObservedRequest> WaitForRecentAsync(
        TestApp app,
        int count = 1,
        ObservedRequestState? state = null,
        CancellationToken ct = default)
    {
        // Wall-clock bound, not an iteration bound: a fixed yield count exhausts early on a loaded
        // runner before the pipeline publishes the record. The class timeout still caps the wait.
        long deadline = Environment.TickCount64 + 5_000;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            RequestActivitySnapshot snapshot = Store(app).Snapshot();
            if (snapshot.Recent.Count >= count && (state is null || snapshot.Recent[0].State == state))
            {
                return snapshot.Recent[0];
            }

            if (Environment.TickCount64 >= deadline)
            {
                throw new InvalidOperationException(
                    $"expected {count} recent request records with state {state?.ToString() ?? "any"}");
            }

            await Task.Yield();
        }
    }

    private static async Task<HttpResponseMessage> SendS1Async(
        TestApp app,
        string? callerId = null,
        string path = "/chat/completions",
        CancellationToken ct = default)
    {
        byte[] requestBytes = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s1", "request.json"), ct);
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new ByteArrayContent(requestBytes),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        if (callerId is not null)
        {
            request.Headers.TryAddWithoutValidation("x-request-id", callerId);
        }

        return await app.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    private static Dictionary<string, string> JsonHeader() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["content-type"] = "application/json",
    };

    [Test]
    public async Task SuccessfulJsonRecorded(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        using HttpResponseMessage response = await SendS1Async(app, ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        ObservedRequest recent = await WaitForRecentAsync(app, ct: ct);
        RequestActivitySnapshot snapshot = Store(app).Snapshot();
        await Assert.That(snapshot.Active).IsEmpty();
        await Assert.That(snapshot.Recent.Count).IsEqualTo(1);
        await Assert.That(recent.State).IsEqualTo(ObservedRequestState.Completed);
        await Assert.That(recent.Status).IsEqualTo(200);
        await Assert.That(recent.Method).IsEqualTo("POST");
        await Assert.That(recent.Endpoint).IsEqualTo("/chat/completions");
        await Assert.That(recent.RequestedModel).IsEqualTo("gpt-4.1");
        await Assert.That(recent.SelectedStrategy).IsEqualTo("chat-completions");
        await Assert.That(recent.Path).IsEqualTo(ObservedRequestPath.PassthroughPatched);
        await Assert.That(recent.DurationMs >= 0).IsTrue();
        await Assert.That(recent.AccountName).IsNull();
        await Assert.That(recent.ErrorSummary).IsNull();
    }

    [Test]
    public async Task Unmatched404Sanitized(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        using HttpResponseMessage response = await SendAsync(app, HttpMethod.Get, "/not-a-route?secret=1", null, ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(404);
        ObservedRequest recent = await WaitForRecentAsync(app, ct: ct);
        await Assert.That(recent.State).IsEqualTo(ObservedRequestState.Failed);
        await Assert.That(recent.Status).IsEqualTo(404);
        await Assert.That(recent.Endpoint).IsEqualTo("unmatched");
        await Assert.That(recent.ErrorSummary).IsEqualTo("Unknown endpoint");
    }

    [Test]
    public async Task Validation400Sanitized(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        using HttpResponseMessage response = await SendAsync(app, HttpMethod.Post, "/chat/completions", "{bad secret prompt", ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        ObservedRequest recent = await WaitForRecentAsync(app, ct: ct);
        await Assert.That(recent.State).IsEqualTo(ObservedRequestState.Failed);
        await Assert.That(recent.Status).IsEqualTo(400);
        await Assert.That(recent.ErrorSummary).IsEqualTo("Request validation failed");
    }

    [Test]
    public async Task UpstreamCategorySanitized(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(upstreamQueueMaxRetries: 0, wrapPrimary: inner =>
        {
            var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
            return new DelegateHttpHandler(async (request, token) =>
            {
                if (request.RequestUri?.AbsolutePath == "/chat/completions")
                {
                    return new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                    {
                        Content = new StringContent(
                            """{"error":{"message":"raw secret upstream detail","type":"rate_limit_error"}}""",
                            Encoding.UTF8,
                            "application/json"),
                    };
                }

                return await invoker.SendAsync(request, token);
            });
        });
        using HttpResponseMessage response = await SendS1Async(app, ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(429);
        ObservedRequest recent = await WaitForRecentAsync(app, ct: ct);
        await Assert.That(recent.State).IsEqualTo(ObservedRequestState.Failed);
        await Assert.That(recent.Status).IsEqualTo(429);
        await Assert.That(recent.ErrorSummary).IsEqualTo("HTTP 429 (rate_limit_error)");
    }

    [Test]
    public async Task Upstream5xxRecordedInRecent(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(upstreamQueueMaxRetries: 0, wrapPrimary: inner =>
        {
            var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
            return new DelegateHttpHandler(async (request, token) =>
            {
                if (request.RequestUri?.AbsolutePath == "/chat/completions")
                {
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError)
                    {
                        Content = new StringContent("raw upstream failure", Encoding.UTF8, "text/plain"),
                    };
                }

                return await invoker.SendAsync(request, token);
            });
        });
        using HttpResponseMessage response = await SendS1Async(app, ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(500);
        ObservedRequest recent = await WaitForRecentAsync(app, ct: ct);
        await Assert.That(recent.State).IsEqualTo(ObservedRequestState.Failed);
        await Assert.That(recent.Status).IsEqualTo(500);
        await Assert.That(recent.ErrorSummary).IsEqualTo("HTTP 500 (upstream_error)");
    }

    [Test]
    public async Task Timeout504SanitizedToUpstreamTimeout(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: Clock(),
            upstreamQueueMaxRetries: 0,
            wrapPrimary: inner =>
            {
                var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
                return new DelegateHttpHandler((request, token) => request.RequestUri?.AbsolutePath == "/chat/completions"
                    ? Task.FromException<HttpResponseMessage>(new TaskCanceledException("fixture timeout"))
                    : invoker.SendAsync(request, token));
            });
        using HttpResponseMessage response = await SendS1Async(app, ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(504);
        ObservedRequest recent = await WaitForRecentAsync(app, ct: ct);
        await Assert.That(recent.State).IsEqualTo(ObservedRequestState.Failed);
        await Assert.That(recent.Status).IsEqualTo(504);
        await Assert.That(recent.ErrorSummary).IsEqualTo("Upstream timeout");
    }

    [Test]
    public async Task StreamRemainsActiveUntilStreamEnd(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(holdStream: true);
        byte[] requestBytes = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s2", "request.json"), ct);
        using HttpResponseMessage response = await HostFixture.PostChatAsync(app.Client, "/chat/completions", requestBytes);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        try
        {
            await using Stream stream = await response.Content.ReadAsStreamAsync(ct);
            byte[] firstFrame = await ReadFirstFrameAsync(stream, ct);
            await Assert.That(firstFrame.Length).IsGreaterThan(0);
            RequestActivitySnapshot during = Store(app).Snapshot();
            await Assert.That(during.Active.Count).IsEqualTo(1);
            await Assert.That(during.Active[0].State).IsEqualTo(ObservedRequestState.Streaming);
            await Assert.That(during.Recent).IsEmpty();

            app.Gate.Release();
            using var body = new MemoryStream();
            body.Write(firstFrame);
            await stream.CopyToAsync(body, ct);

            ObservedRequest recent = await WaitForRecentAsync(app, ct: ct);
            RequestActivitySnapshot after = Store(app).Snapshot();
            await Assert.That(after.Active).IsEmpty();
            await Assert.That(recent.State).IsEqualTo(ObservedRequestState.Completed);
            await Assert.That(recent.Status).IsEqualTo(200);
        }
        finally
        {
            app.Gate.Release();
        }
    }

    [Test]
    public async Task AbortBeforeHeadersRecordedAborted(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        MockScriptGate gate = app.Control.ScriptGate("abort-before-headers");
        app.Control.SetScript(MockEndpointMap.ChatPath, new MockScriptStep(Gate: "abort-before-headers"));
        using var client = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task<HttpResponseMessage> pending = SendS1Async(app, ct: client.Token);
        await gate.Entered.WaitAsync(ct);
        await client.CancelAsync();
        try
        {
            using HttpResponseMessage response = await pending;
            _ = response;
        }
        catch (Exception exception) when (exception is OperationCanceledException or HttpRequestException)
        {
        }

        await gate.Cancelled.WaitAsync(ct);
        // The completed record can surface before the abort registration corrects it to Aborted, so the
        // assertion waits for the settled state instead of racing that correction.
        ObservedRequest recent = await WaitForRecentAsync(app, ct: ct, state: ObservedRequestState.Aborted);
        await Assert.That(recent.State).IsEqualTo(ObservedRequestState.Aborted);
        await Assert.That(Store(app).Snapshot().Totals.Aborted).IsEqualTo(1);
    }

    [Test]
    public async Task AbortMidStreamRecordedAborted(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        string prefix = await FirstFrameAsync(app, ChatPath, ct);
        app.Control.SetScript(MockEndpointMap.ChatPath, new MockScriptStep(
            Headers: Headers("Content-Type", "text/event-stream"),
            Body: prefix,
            AfterBodyGate: "abort-mid-stream"));
        MockScriptGate gate = app.Control.ScriptGate("abort-mid-stream");
        Task<HttpResponseMessage> pending = PostAsync(app, ChatPath, ct, BodyFor(ChatPath, ",\"stream\":true"));
        try
        {
            using HttpResponseMessage response = await pending.WaitAsync(ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            await using Stream stream = await response.Content.ReadAsStreamAsync(ct);
            byte[] frame = await ReadFirstFrameAsync(stream, ct);
            await Assert.That(frame.Length).IsGreaterThan(0);
            await gate.Entered.WaitAsync(ct);
        }
        finally
        {
            gate.Release();
        }

        await gate.Cancelled.WaitAsync(ct);
        // The completed record can surface before the abort registration corrects it to Aborted, so the
        // assertion waits for the settled state instead of racing that correction.
        ObservedRequest recent = await WaitForRecentAsync(app, ct: ct, state: ObservedRequestState.Aborted);
        await Assert.That(recent.State).IsEqualTo(ObservedRequestState.Aborted);
    }

    [Test]
    public async Task LateAbortVsFailedKeepsFailed(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        using HttpResponseMessage response = await SendAsync(app, HttpMethod.Post, "/chat/completions", "{bad", ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        ObservedRequest failed = await WaitForRecentAsync(app, ct: ct);
        await Assert.That(failed.State).IsEqualTo(ObservedRequestState.Failed);
        Store(app).MarkAborted(failed.RequestId);
        RequestActivitySnapshot snapshot = Store(app).Snapshot();
        await Assert.That(snapshot.Recent[0].State).IsEqualTo(ObservedRequestState.Failed);
        await Assert.That(snapshot.Totals.Failed).IsEqualTo(1);
        await Assert.That(snapshot.Totals.Aborted).IsEqualTo(0);
    }

    [Test]
    public async Task ResponsesTerminalFailureRecordedAsFailed(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(modelsBody: Catalog);
        app.Control.SetScript(MockEndpointMap.ResponsesPath, new MockScriptStep(
            Headers: Headers("Content-Type", "text/event-stream"),
            Body: FailedResponseSse));
        using HttpResponseMessage response = await PostAsync(app, ResponsesPath, ct, Responses(Source, ",\"stream\":true"));
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        _ = await response.Content.ReadAsStringAsync(ct);
        ObservedRequest recent = await WaitForRecentAsync(app, ct: ct);
        await Assert.That(recent.State).IsEqualTo(ObservedRequestState.Failed);
        await Assert.That(recent.Status).IsEqualTo(200);
        await Assert.That(recent.ErrorSummary).IsEqualTo("Upstream HTTP 200 (response_failed)");
    }

    [Test]
    public async Task ResponsesEofWithoutTerminalRecordedAsFailed(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(modelsBody: Catalog);
        app.Control.SetScript(MockEndpointMap.ResponsesPath, new MockScriptStep(
            Headers: Headers("Content-Type", "text/event-stream"),
            Body: CreatedOnlySse));
        using HttpResponseMessage response = await PostAsync(app, ResponsesPath, ct, Responses(Source, ",\"stream\":true"));
        _ = await response.Content.ReadAsStringAsync(ct);
        ObservedRequest recent = await WaitForRecentAsync(app, ct: ct);
        await Assert.That(recent.State).IsEqualTo(ObservedRequestState.Failed);
        await Assert.That(recent.ErrorSummary).IsEqualTo("Upstream HTTP 200 (response_stream_eof)");
    }

    [Test]
    public async Task MessagesViaResponsesTerminalFailureRecorded(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(modelsBody: Catalog);
        app.Control.SetScript(MockEndpointMap.ResponsesPath, new MockScriptStep(
            Headers: Headers("Content-Type", "text/event-stream"),
            Body: FailedResponseSse));
        const string body = """{"model":"gpt-4.1","max_tokens":32,"stream":true,"messages":[{"role":"user","content":"hi"}]}""";
        using HttpResponseMessage response = await SendAsync(app, HttpMethod.Post, "/v1/messages", body, ct);
        _ = await response.Content.ReadAsStringAsync(ct);
        ObservedRequest recent = await WaitForRecentAsync(app, ct: ct);
        await Assert.That(recent.State).IsEqualTo(ObservedRequestState.Failed);
        await Assert.That(recent.ErrorSummary).IsEqualTo("Upstream HTTP 200 (response_failed)");
        await Assert.That(recent.SelectedStrategy).IsEqualTo("responses-api");
        await Assert.That(recent.Path).IsEqualTo(ObservedRequestPath.Translated);
    }

    [Test]
    public async Task ModelTraceStrategyAndEffectsRecorded(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        app.Control.SetScript(MockEndpointMap.ChatPath, new MockScriptStep(Headers: JsonHeader(), Body: ChatJson));
        using HttpResponseMessage response = await SendAsync(
            app,
            HttpMethod.Post,
            "/chat/completions",
            """{"model":"claude-opus-5-5","messages":[{"role":"user","content":"hi"}],"extra_field":1,"bad field with space":2}""",
            ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        ObservedRequest recent = await WaitForRecentAsync(app, ct: ct);
        await Assert.That(recent.RequestedModel).IsEqualTo("claude-opus-5-5");
        await Assert.That(recent.EffectiveModel).IsEqualTo("claude-opus-5.5");
        await Assert.That(recent.ModelTransforms.Count).IsEqualTo(1);
        await Assert.That(recent.ModelTransforms[0].Tag).IsEqualTo("AUTO_CORRECT");
        await Assert.That(recent.ModelTransforms[0].From).IsEqualTo("claude-opus-5-5");
        await Assert.That(recent.ModelTransforms[0].To).IsEqualTo("claude-opus-5.5");
        await Assert.That(recent.SelectedStrategy).IsEqualTo("chat-completions");
        await Assert.That(recent.Path).IsEqualTo(ObservedRequestPath.PassthroughPatched);
        await Assert.That(recent.Effects.Any(item => item.Id == "model.auto_correct" && item.Count == 1)).IsTrue();
        await Assert.That(recent.Effects.Any(item => item.Id == "strategy.chat_completions" && item.Count == 1)).IsTrue();
        await Assert.That(recent.Effects.Any(item => item.Id == "lossy_field_ignored:extra_field")).IsTrue();
        await Assert.That(recent.Effects.Any(item => item.Id.Contains("bad field", StringComparison.Ordinal))).IsFalse();
        using HttpResponseMessage requests = await SendAsync(app, HttpMethod.Get, "/dashboard/api/requests", null, ct);
        await Assert.That((int)requests.StatusCode).IsEqualTo(200);
        string requestsBody = await requests.Content.ReadAsStringAsync(ct);
        await Assert.That(requestsBody.Contains("bad field with space", StringComparison.Ordinal)).IsFalse();
        await Assert.That(requestsBody.Contains("lossy_field_ignored:bad", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task FailedFallbackPreservesSourceThenSuccessfulFallbackTrace(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: Clock(),
            modelsBody: Catalog,
            overloadFallbacks: Fallback(Source, Target),
            upstreamQueueMaxRetries: 0);
        app.Control.SetScript(
            MockEndpointMap.ChatPath,
            Capacity(),
            new MockScriptStep(Status: 500, Headers: JsonHeader(), Body: "{}"));
        using (HttpResponseMessage failed = await PostAsync(app, ChatPath, ct))
        {
            await Assert.That((int)failed.StatusCode).IsEqualTo(500).Because(await failed.Content.ReadAsStringAsync(ct));
        }

        await WaitForRecentAsync(app, ct: ct);
        ObservedRequest sourceOnly = Store(app).Snapshot().Recent[0];
        await Assert.That(sourceOnly.State).IsEqualTo(ObservedRequestState.Failed);
        await Assert.That(sourceOnly.RequestedModel).IsEqualTo(Source);
        await Assert.That(sourceOnly.SelectedStrategy).IsEqualTo("chat-completions");
        await Assert.That(sourceOnly.Path).IsEqualTo(ObservedRequestPath.PassthroughPatched);
        await Assert.That(sourceOnly.ModelTransforms.Any(step => step.Tag == "OVERLOAD_FALLBACK")).IsFalse();

        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(), new MockScriptStep(Headers: JsonHeader(), Body: ChatJson));
        using (HttpResponseMessage succeeded = await PostAsync(app, ChatPath, ct))
        {
            await Assert.That((int)succeeded.StatusCode).IsEqualTo(200).Because(await succeeded.Content.ReadAsStringAsync(ct));
        }

        for (int index = 0; index < 10_000; index++)
        {
            ObservedRequest candidate = Store(app).Snapshot().Recent[0];
            if (candidate.State == ObservedRequestState.Completed)
            {
                break;
            }

            await Task.Yield();
        }

        ObservedRequest fallback = Store(app).Snapshot().Recent[0];
        await Assert.That(fallback.State).IsEqualTo(ObservedRequestState.Completed);
        await Assert.That(fallback.RequestedModel).IsEqualTo(Source);
        await Assert.That(fallback.EffectiveModel).IsEqualTo(Target);
        await Assert.That(fallback.SelectedStrategy).IsEqualTo("chat-completions");
        await Assert.That(fallback.Path).IsEqualTo(ObservedRequestPath.PassthroughPatched);
        ObservedModelTransform hop = fallback.ModelTransforms.Single(step => step.Tag == "OVERLOAD_FALLBACK");
        await Assert.That(hop.From).IsEqualTo(Source);
        await Assert.That(hop.To).IsEqualTo(Target);
    }

    [Test]
    public async Task CrossWireFallbackRecordsComposedTraceOnce(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: Clock(),
            jitter: () => 0,
            modelsBody: Catalog,
            overloadFallbacks: Fallback(MessagesSource, "claude-sonnet-5"),
            upstreamQueueMaxRetries: 0);
        app.Control.SetScript(MockEndpointMap.MessagesPath, Capacity());
        app.Control.SetScript(MockEndpointMap.ChatPath, new MockScriptStep(Headers: JsonHeader(), Body: ChatJson));
        using HttpResponseMessage response = await PostAsync(app, MessagesPath, ct, Messages("claude-opus-5-5"));
        await Assert.That((int)response.StatusCode).IsEqualTo(200).Because(await response.Content.ReadAsStringAsync(ct));

        for (int index = 0; index < 10_000; index++)
        {
            if (Store(app).Snapshot().Recent.Count > 0 && Store(app).Snapshot().Recent[0].State == ObservedRequestState.Completed)
            {
                break;
            }

            await Task.Yield();
        }

        RequestActivitySnapshot snapshot = Store(app).Snapshot();
        ObservedRequest fallback = snapshot.Recent[0];
        await Assert.That(fallback.State).IsEqualTo(ObservedRequestState.Completed);
        await Assert.That(fallback.RequestedModel).IsEqualTo("claude-opus-5-5");
        await Assert.That(fallback.EffectiveModel).IsEqualTo("claude-sonnet-5");
        await Assert.That(fallback.ModelTransforms.Count).IsEqualTo(2);
        await Assert.That(fallback.ModelTransforms.Count(step => step.Tag == "OVERLOAD_FALLBACK")).IsEqualTo(1);
        ObservedModelTransform corrected = fallback.ModelTransforms[0];
        await Assert.That(corrected.Tag).IsEqualTo("AUTO_CORRECT");
        await Assert.That(corrected.From).IsEqualTo("claude-opus-5-5");
        await Assert.That(corrected.To).IsEqualTo("claude-opus-5.5");
        ObservedModelTransform hop = fallback.ModelTransforms[1];
        await Assert.That(hop.Tag).IsEqualTo("OVERLOAD_FALLBACK");
        await Assert.That(hop.From).IsEqualTo("claude-opus-5.5");
        await Assert.That(hop.To).IsEqualTo("claude-sonnet-5");
        await Assert.That(fallback.Effects.Count(effect => effect.Id == "model.auto_correct" && effect.Count == 1)).IsEqualTo(1);
        await Assert.That(fallback.Effects.Count(effect => effect.Id == "model.overload_fallback" && effect.Count == 1)).IsEqualTo(1);
    }

    [Test]
    public async Task NonPipelineResourceAndModelRecoveryEffectsAttributed(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            jitter: () => 0,
            modelsBody: "{\"data\":[]}");
        app.Control.SetScript(
            MockEndpointMap.ModelsPath,
            Capacity(),
            new MockScriptStep(Headers: JsonHeader(), Body: Catalog));
        long checkpoint = clock.TimerSequence;
        Task<HttpResponseMessage> modelsPending = SendAsync(app, HttpMethod.Get, "/models", null, ct);
        await AdvanceZeroRetriesAsync(clock, checkpoint, ct);
        using (HttpResponseMessage models = await modelsPending.WaitAsync(ct))
        {
            await Assert.That((int)models.StatusCode).IsEqualTo(200);
            _ = await models.Content.ReadAsStringAsync(ct);
        }

        await WaitForRecentAsync(app, ct: ct);

        app.Control.SetScript(
            MockEndpointMap.ResponsesInputTokensPath,
            Capacity(),
            new MockScriptStep(Headers: JsonHeader(), Body: "{\"input_tokens\":7}"));
        checkpoint = clock.TimerSequence;
        Task<HttpResponseMessage> tokensPending = SendAsync(
            app,
            HttpMethod.Post,
            "/responses/input_tokens",
            "{\"input\":\"hi\"}",
            ct);
        await AdvanceZeroRetriesAsync(clock, checkpoint, ct);
        using (HttpResponseMessage tokens = await tokensPending.WaitAsync(ct))
        {
            await Assert.That((int)tokens.StatusCode).IsEqualTo(200).Because(await tokens.Content.ReadAsStringAsync(ct));
            _ = await tokens.Content.ReadAsStringAsync(ct);
        }

        for (int index = 0; index < 10_000; index++)
        {
            if (Store(app).Snapshot().Recent.Count >= 2)
            {
                break;
            }

            await Task.Yield();
        }

        RequestActivitySnapshot snapshot = Store(app).Snapshot();
        ObservedRequest modelRecord = snapshot.Recent.Single(item => item.Endpoint == "/models");
        ObservedRequest resourceRecord = snapshot.Recent.Single(item => item.Endpoint == "/responses/input_tokens");
        foreach (ObservedRequest record in new[] { modelRecord, resourceRecord })
        {
            await Assert.That(record.State).IsEqualTo(ObservedRequestState.Completed);
            string[] effects = record.Effects.Select(static effect => effect.Id).ToArray();
            await Assert.That(effects).Contains("recovery.cooldown");
            await Assert.That(effects).Contains("recovery.retry");
            await Assert.That(record.Path).IsNull();
        }
    }

    [Test]
    public async Task TierPathFollowsPassthroughDecision(CancellationToken ct)
    {
        await Assert.That(GenerativePipelineRunner.MapObservedPath(PassthroughTier.ForwardRaw))
            .IsEqualTo(ObservedRequestPath.ForwardRaw);
        await Assert.That(GenerativePipelineRunner.MapObservedPath(PassthroughTier.PassthroughPatched))
            .IsEqualTo(ObservedRequestPath.PassthroughPatched);
        await Assert.That(GenerativePipelineRunner.MapObservedPath(PassthroughTier.Translated))
            .IsEqualTo(ObservedRequestPath.Translated);

        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: Clock(),
            jitter: () => 0,
            modelsBody: Catalog,
            overloadFallbacks: Fallback(TranslatedMessagesSource, TranslatedMessagesTarget),
            upstreamQueueMaxRetries: 0);
        app.Control.SetScript(
            MockEndpointMap.ChatPath,
            Capacity(),
            new MockScriptStep(Headers: JsonHeader(), Body: ChatJson));
        using HttpResponseMessage response = await PostAsync(app, MessagesPath, ct, Messages(TranslatedMessagesSource));
        await Assert.That((int)response.StatusCode).IsEqualTo(200).Because(await response.Content.ReadAsStringAsync(ct));

        for (int index = 0; index < 10_000; index++)
        {
            if (Store(app).Snapshot().Recent.Count > 0 && Store(app).Snapshot().Recent[0].State == ObservedRequestState.Completed)
            {
                break;
            }

            await Task.Yield();
        }

        ObservedRequest recent = Store(app).Snapshot().Recent[0];
        await Assert.That(recent.State).IsEqualTo(ObservedRequestState.Completed);
        await Assert.That(recent.EffectiveModel).IsEqualTo(TranslatedMessagesTarget);
        await Assert.That(recent.Path).IsEqualTo(ObservedRequestPath.Translated);

        app.Control.SetScript(MockEndpointMap.ChatPath, new MockScriptStep(Headers: JsonHeader(), Body: ChatJson));
        using HttpResponseMessage chat = await PostAsync(app, ChatPath, ct);
        await Assert.That((int)chat.StatusCode).IsEqualTo(200);
        for (int index = 0; index < 10_000; index++)
        {
            if (Store(app).Snapshot().Recent.Count >= 2)
            {
                break;
            }

            await Task.Yield();
        }

        ObservedRequest chatRecent = Store(app).Snapshot().Recent[0];
        await Assert.That(chatRecent.Endpoint).IsEqualTo(ChatPath);
        await Assert.That(chatRecent.Path).IsEqualTo(ObservedRequestPath.PassthroughPatched);
    }

    private static async Task<byte[]> ReadFirstFrameAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var collected = new MemoryStream();
        int newlines = 0;
        byte[] one = new byte[1];
        while (true)
        {
            int read = await stream.ReadAsync(one, cancellationToken);
            if (read == 0)
            {
                return collected.ToArray();
            }

            collected.WriteByte(one[0]);
            if (one[0] == (byte)'\n')
            {
                newlines++;
                if (newlines == 2)
                {
                    return collected.ToArray();
                }
            }
            else
            {
                newlines = 0;
            }
        }
    }

    [Test]
    public async Task UpstreamDiagnosticRequestIdReplacedByCorrelationOnErrorAndLocal500(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(upstreamQueueMaxRetries: 0);
        Dictionary<string, string> errorHeaders = Headers("retry-after", "7");
        errorHeaders["x-request-id"] = "mock-correlation-0001";
        errorHeaders["x-github-request-id"] = "upstream-github-id";
        app.Control.SetScript(
            MockEndpointMap.ChatPath,
            new MockScriptStep(
                Status: 429,
                Headers: errorHeaders,
                Body: """{"error":{"message":"busy","type":"rate_limit_error"}}"""),
            new MockScriptStep(
                Headers: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["content-type"] = "application/json",
                    ["x-request-id"] = "invalid-body-request",
                },
                Body: "{bad"));
        using (HttpResponseMessage upstreamError = await SendS1Async(app, callerId: "caller-error-id", ct: ct))
        {
            await Assert.That((int)upstreamError.StatusCode).IsEqualTo(429);
            await Assert.That(Header(upstreamError, "x-request-id")).IsEqualTo("caller-error-id");
            await Assert.That(Header(upstreamError, "x-request-id")).IsNotEqualTo("mock-correlation-0001");
        }

        await WaitForRecentAsync(app, ct: ct);
        using (HttpResponseMessage local500 = await SendS1Async(app, callerId: "caller-local-id", ct: ct))
        {
            await Assert.That((int)local500.StatusCode).IsEqualTo(500);
            await Assert.That(Header(local500, "x-request-id")).IsEqualTo("caller-local-id");
            await Assert.That(Header(local500, "x-request-id")).IsNotEqualTo("invalid-body-request");
        }

        RequestCorrelationAccessor accessor = new();
        RequestCorrelationMiddleware middleware = new(accessor);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probeContext = new AwaitProbeSynchronizationContext();
        SynchronizationContext? previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(probeContext);
        RequestCorrelation? boundInNext = null;
        Task invoke;
        try
        {
            invoke = middleware.InvokeAsync(new DefaultHttpContext(), _ =>
            {
                boundInNext = accessor.Current;
                return release.Task;
            });
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }

        await Assert.That(boundInNext).IsNotNull();
        await Assert.That(probeContext.PostCount).IsEqualTo(0);
        release.SetResult();
        await invoke;
        await Assert.That(probeContext.PostCount).IsGreaterThan(0);
        await Assert.That(accessor.Current).IsNull();
    }

    private sealed class AwaitProbeSynchronizationContext : SynchronizationContext
    {
        private int _postCount;

        public int PostCount => Volatile.Read(ref _postCount);

        public override void Post(SendOrPostCallback callback, object? state)
        {
            Interlocked.Increment(ref _postCount);
            base.Post(callback, state);
        }
    }
}
