using System.Buffers;
using System.IO.Pipelines;
using System.Net;
using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.ModelsList;
using Ghcp.Features.UpstreamAdmission;
using Ghcp.Kernel.Wire;
using Ghcp.MockUpstream;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using static Ghcp.HostTests.RecoveryRouteProbe;

namespace Ghcp.HostTests;

public sealed class UpstreamTimeoutTests
{
    [Test, Timeout(10_000)]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ConcurrentColdModelsRequestsKeepTheirDeadlineWithOrWithoutTakingOver(bool takeOver, CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        TimeSpan deadline = TimeSpan.FromSeconds(3);
        var releaseFirstDispatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int holdNextModelsCompletion = 0;
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: """{"data":[]}""",
            upstreamTimeoutSeconds: 3, wrapPrimary: inner => new HoldModelsCompletionHandler(inner,
                () => Interlocked.Exchange(ref holdNextModelsCompletion, 0) == 1, releaseFirstDispatch.Task));
        if (!takeOver)
        {
            Interlocked.Exchange(ref holdNextModelsCompletion, 1);
        }

        const string wire = MockEndpointMap.ModelsPath;
        MockScriptGate first = app.Control.ScriptGate("first-cold-models");
        MockScriptGate second = app.Control.ScriptGate("second-cold-models");
        app.Control.ResetPathCounts();
        app.Control.SetScript(wire, new MockScriptStep(Gate: "first-cold-models"), new MockScriptStep(Gate: "second-cold-models"));
        Task<HttpResponseMessage> holder = SendAsync(app, HttpMethod.Get, "/models", null, ct);
        try
        {
            await first.Entered.WaitAsync(ct);
            clock.Advance(TimeSpan.FromSeconds(1));
            long checkpoint = clock.TimerSequence;
            using var body = new MemoryStream();
            var context = new DefaultHttpContext { RequestAborted = ct };
            context.Request.Method = "GET";
            context.Request.Path = "/v1/models";
            context.Response.Body = body;
            // With the guard disabled, calling the handler directly reaches the shared load's await
            // before returning the pending task. There is no server-thread race with advancing time.
            Task waiter = app.Services.GetRequiredService<ModelsListHandler>().HandleAsync(context);
            await clock.WaitForTimerAsync(deadline, checkpoint).WaitAsync(ct);
            await Assert.That(app.Control.GetPathCount(wire)).IsEqualTo(1);

            clock.Advance(TimeSpan.FromSeconds(2));
            await first.Cancelled.WaitAsync(ct);
            if (takeOver)
            {
                await second.Entered.WaitAsync(ct);
            }

            clock.Advance(TimeSpan.FromSeconds(1));
            await waiter.WaitAsync(ct);
            await Assert.That(context.Response.StatusCode).IsEqualTo(504);
            using JsonDocument payload = JsonDocument.Parse(body.ToArray());
            JsonElement error = payload.RootElement.GetProperty("error");
            await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("timeout_error");
            await Assert.That(error.GetProperty("message").GetString()).IsEqualTo(TimeoutMessage);
            if (takeOver)
            {
                await second.Cancelled.WaitAsync(ct);
            }

            await Assert.That(app.Control.GetPathCount(wire)).IsEqualTo(takeOver ? 2 : 1);
        }
        finally
        {
            releaseFirstDispatch.TrySetResult();
            first.Release();
            second.Release();
        }

        using HttpResponseMessage firstResponse = await holder.WaitAsync(ct);
        await ErrorAsync(firstResponse, 504, "timeout_error", TimeoutMessage, ct);
    }

    [Test, Timeout(10_000)]
    [Arguments(ChatPath)]
    [Arguments(MessagesPath)]
    [Arguments(ResponsesPath)]
    [Arguments("/usage")]
    public async Task TotalDeadlineBeforeHeadersMapsToRouteDialect(string route, CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog, upstreamTimeoutSeconds: 3);
        MockScriptGate gate = app.Control.ScriptGate("before-headers");
        string wire = route == "/usage" ? MockEndpointMap.UsagePath : WirePath(route);
        app.Control.SetScript(wire, new MockScriptStep(Gate: "before-headers"));
        Task<HttpResponseMessage> pending = route == "/usage"
            ? SendAsync(app, HttpMethod.Get, route, null, ct)
            : PostAsync(app, route, ct);
        try
        {
            await gate.Entered.WaitAsync(ct);
            clock.Advance(TimeSpan.FromSeconds(3));
            using HttpResponseMessage response = await pending.WaitAsync(ct);
            await ErrorAsync(response, 504, "timeout_error", TimeoutMessage, ct, anthropic: route == MessagesPath);
            await gate.Cancelled.WaitAsync(ct);
            await Assert.That(app.Control.GetPathCount(wire)).IsEqualTo(1);
        }
        finally
        {
            gate.Release();
        }
    }

    [Test, Timeout(10_000)]
    public async Task DeadlineWhileQueuedDoesNotSendTheTimedOutRequest(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        var queued = new AdmissionSignal(static e => e.Kind == AdmissionEventKind.Queued);
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog, upstreamTimeoutSeconds: 3,
            upstreamQueueConcurrency: 1, configureBuilder: builder => builder.Services.AddSingleton<IUpstreamAdmissionObserver>(queued));
        UpstreamAdmissionQueue queue = app.Services.GetRequiredService<UpstreamAdmissionQueue>();
        using AdmissionLease holder = await queue.AcquireAsync(new AdmissionRequest(EffectiveModel: Source), ct);
        Task<HttpResponseMessage> pending = PostAsync(app, MessagesPath, ct);
        await queued.Event.WaitAsync(ct);
        clock.Advance(TimeSpan.FromSeconds(3));
        using HttpResponseMessage response = await pending.WaitAsync(ct);
        await ErrorAsync(response, 504, "timeout_error", TimeoutMessage, ct, anthropic: true);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.MessagesPath)).IsEqualTo(0);
        await Assert.That(queue.Snapshot().Pending).IsEqualTo(0);
        holder.Release();
        using HttpResponseMessage next = await PostAsync(app, MessagesPath, ct);
        await Assert.That((int)next.StatusCode).IsEqualTo(200);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.MessagesPath)).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task SharedDeadlineWhileFallbackIsQueuedReturnsTimeoutNotSourceError(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        var fallbackQueued = new AdmissionSignal(static e => e.Kind == AdmissionEventKind.Queued && e.EffectiveModel == Target);
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog,
            upstreamTimeoutSeconds: 3, upstreamQueueConcurrency: 1, upstreamQueueMaxRetries: 0,
            overloadFallbacks: Fallback(), configureBuilder: builder =>
                builder.Services.AddSingleton<IUpstreamAdmissionObserver>(fallbackQueued));
        UpstreamAdmissionQueue queue = app.Services.GetRequiredService<UpstreamAdmissionQueue>();
        MockScriptGate source = app.Control.ScriptGate("hold-source-capacity-response");
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity() with { Gate = "hold-source-capacity-response" });
        Task<HttpResponseMessage> pending = PostAsync(app, ChatPath, ct);
        try
        {
            await source.Entered.WaitAsync(ct);
            clock.Advance(TimeSpan.FromSeconds(1));
            // Queue a holder ahead of the fallback before the source releases the only slot.
            ValueTask<AdmissionLease> nextSlot = queue.AcquireAsync(new AdmissionRequest(EffectiveModel: MessagesSource), ct);
            source.Release();
            using AdmissionLease holder = await nextSlot;
            await fallbackQueued.Event.WaitAsync(ct);

            clock.Advance(TimeSpan.FromSeconds(2));
            using HttpResponseMessage response = await pending.WaitAsync(ct);
            await ErrorAsync(response, 504, "timeout_error", TimeoutMessage, ct);
            await Assert.That(queue.Snapshot().Pending).IsEqualTo(0);
            await Assert.That(queue.Snapshot().Active).IsEqualTo(1);

            holder.Release();
            using HttpResponseMessage next = await PostAsync(app, MessagesPath, ct);
            await Assert.That((int)next.StatusCode).IsEqualTo(200);
            await Assert.That(app.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(1);
        }
        finally
        {
            source.Release();
        }
    }

    [Test, Timeout(10_000)]
    [Arguments(ChatPath)]
    [Arguments(MessagesPath)]
    [Arguments(ResponsesPath)]
    public async Task TotalDeadlineAfterCommitClosesStreamWithoutNewFrame(string route, CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog, upstreamTimeoutSeconds: 3);
        string prefix = await FirstFrameAsync(app, route, ct);
        string wire = WirePath(route);
        MockScriptGate gate = app.Control.ScriptGate("after-first-frame");
        app.Control.SetScript(wire, new MockScriptStep(Headers: Headers("Content-Type", "text/event-stream"),
            Body: prefix, AfterBodyGate: "after-first-frame"));
        try
        {
            using HttpResponseMessage response = await PostAsync(app, route, ct, BodyFor(route, ",\"stream\":true"));
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));
            await Assert.That(await ReadFrameAsync(reader, ct)).IsEqualTo(prefix);
            await gate.Entered.WaitAsync(ct);
            clock.Advance(TimeSpan.FromSeconds(3));
            await Assert.That(await reader.ReadToEndAsync(ct)).IsEqualTo(string.Empty);
            await gate.Cancelled.WaitAsync(ct);
            await Assert.That(app.Control.GetPathCount(wire)).IsEqualTo(1);
        }
        finally
        {
            gate.Release();
        }
    }

    [Test, Timeout(10_000)]
    [Arguments(ChatPath, ClientProtocol.OpenAiChat)]
    [Arguments(MessagesPath, ClientProtocol.AnthropicMessages)]
    [Arguments(ResponsesPath, ClientProtocol.OpenAiResponses)]
    public async Task TotalDeadlineCancelsAFlushStalledAfterTheFirstFrame(string route, ClientProtocol protocol, CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        FrameStream upstream = null!;
        string wire = WirePath(route);
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog,
            upstreamTimeoutSeconds: 3, upstreamQueueConcurrency: 1, wrapPrimary: inner =>
            {
                var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
                return new DelegateHttpHandler((request, token) => request.RequestUri?.AbsolutePath == wire
                    ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(upstream) })
                    : invoker.SendAsync(request, token));
            });
        string firstFrame = await FirstFrameAsync(app, route, ct);
        upstream = new FrameStream(Encoding.UTF8.GetBytes(firstFrame));

        var writer = new BackpressuredWriter();
        var context = new DefaultHttpContext { RequestAborted = ct };
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(BodyFor(route, ",\"stream\":true")));
        context.Features.Set<IHttpResponseBodyFeature>(new BackpressuredBodyFeature(writer));
        GenerativePipelineRunner runner = app.Services.GetRequiredService<GenerativePipelineRunner>();
        UpstreamAdmissionQueue queue = app.Services.GetRequiredService<UpstreamAdmissionQueue>();
        Task<PatchOutcome?> pending = runner.ExecuteAsync(context, protocol, ct);
        await writer.Blocked.WaitAsync(ct);
        await Assert.That(writer.CommittedFrame).IsEqualTo(firstFrame);
        await Assert.That(queue.Snapshot().Active).IsEqualTo(1);

        clock.Advance(TimeSpan.FromSeconds(3));
        PatchOutcome outcome = await pending.WaitAsync(ct)
            ?? throw new InvalidOperationException("the stream did not produce an outcome.");
        await Assert.That(outcome.Effects.Contains("stream_upstream_failed")).IsTrue();
        await Assert.That(context.Response.StatusCode).IsEqualTo(200);
        await Assert.That(writer.Flushes).IsEqualTo(2);
        await Assert.That(writer.BufferedFrames).IsEqualTo(firstFrame + firstFrame);
        await Assert.That(upstream.CanRead).IsFalse();
        await Assert.That(queue.Snapshot().Active).IsEqualTo(0);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    [Arguments(false)]
    [Arguments(true)]
    public async Task StandaloneChatWriterStillCancelsBlockedFlushOnClientAbort(bool separateUpstreamToken, CancellationToken ct)
    {
        using var clientAbort = new CancellationTokenSource();
        using var upstream = new FrameStream("data: {\"choices\":[{\"index\":0,\"delta\":{\"content\":\"test\"}}]}\n\n"u8.ToArray());
        var writer = new BackpressuredWriter();
        var context = new DefaultHttpContext { RequestAborted = clientAbort.Token };
        context.Features.Set<IHttpResponseBodyFeature>(new BackpressuredBodyFeature(writer));

        Task<bool> pending = CopilotChatResponseShaper.WriteStreamAsync(context.Response, upstream,
            separateUpstreamToken ? ct : CancellationToken.None);
        await writer.Blocked.WaitAsync(ct);
        clientAbort.Cancel();
        await Assert.ThrowsAsync<TaskCanceledException>(() => pending.WaitAsync(ct));
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ZeroDisablesDeadlineForPendingFetch(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog, upstreamTimeoutSeconds: 0);
        MockScriptGate gate = app.Control.ScriptGate("timeout-disabled");
        app.Control.SetScript(MockEndpointMap.ChatPath, new MockScriptStep(Gate: "timeout-disabled"));
        Task<HttpResponseMessage> pending = PostAsync(app, ChatPath, ct);
        try
        {
            await gate.Entered.WaitAsync(ct);
            clock.Advance(TimeSpan.FromSeconds(1801));
        }
        finally
        {
            gate.Release();
        }

        using HttpResponseMessage response = await pending.WaitAsync(ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task DeadlineCountsTimeSpentBackingOff(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, jitter: static () => 0,
            modelsBody: Catalog, upstreamTimeoutSeconds: 3);
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(429, retryAfter: "30"), new MockScriptStep());
        long checkpoint = clock.TimerSequence;
        Task<HttpResponseMessage> pending = PostAsync(app, ChatPath, ct);
        await clock.WaitForTimerAsync(TimeSpan.FromSeconds(30), checkpoint).WaitAsync(ct);
        clock.Advance(TimeSpan.FromSeconds(3));
        using HttpResponseMessage response = await pending.WaitAsync(ct);
        await ErrorAsync(response, 504, "timeout_error", TimeoutMessage, ct);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task RateLimitWaitIsNotPartOfUpstreamDeadline(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog,
            upstreamTimeoutSeconds: 3, rateLimitSeconds: 10, wait: true);
        using HttpResponseMessage first = await PostAsync(app, ChatPath, ct);
        await Assert.That((int)first.StatusCode).IsEqualTo(200);
        MockScriptGate gate = app.Control.ScriptGate("after-guard");
        app.Control.SetScript(MockEndpointMap.ChatPath, new MockScriptStep(Gate: "after-guard"));
        long checkpoint = clock.TimerSequence;
        Task<HttpResponseMessage> pending = PostAsync(app, ChatPath, ct);
        try
        {
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(10), checkpoint).WaitAsync(ct);
            clock.Advance(TimeSpan.FromSeconds(10));
            await gate.Entered.WaitAsync(ct);
            clock.Advance(TimeSpan.FromSeconds(3));
            using HttpResponseMessage response = await pending.WaitAsync(ct);
            await ErrorAsync(response, 504, "timeout_error", TimeoutMessage, ct);
            await gate.Cancelled.WaitAsync(ct);
        }
        finally
        {
            gate.Release();
        }
    }

    private sealed class FrameStream(byte[] frame) : MemoryStream([.. frame, .. frame])
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, frame.Length)], cancellationToken);
    }

    private sealed class BackpressuredBodyFeature(PipeWriter writer) : StreamResponseBodyFeature(Stream.Null), IHttpResponseBodyFeature
    {
        PipeWriter IHttpResponseBodyFeature.Writer => writer;
    }

    private sealed class BackpressuredWriter : PipeWriter
    {
        private readonly ArrayBufferWriter<byte> _buffer = new();
        private readonly TaskCompletionSource _blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<FlushResult> _flush = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Blocked => _blocked.Task;
        public int Flushes { get; private set; }
        public string? CommittedFrame { get; private set; }
        public string BufferedFrames => Encoding.UTF8.GetString(_buffer.WrittenSpan);

        public override void Advance(int bytes) => _buffer.Advance(bytes);
        public override Memory<byte> GetMemory(int sizeHint = 0) => _buffer.GetMemory(sizeHint);
        public override Span<byte> GetSpan(int sizeHint = 0) => _buffer.GetSpan(sizeHint);
        public override void CancelPendingFlush() => throw new NotSupportedException();
        public override void Complete(Exception? exception = null) { }

        public override async ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default)
        {
            if (++Flushes == 1)
            {
                CommittedFrame = BufferedFrames;
                return new FlushResult(isCanceled: false, isCompleted: false);
            }

            _blocked.TrySetResult();
            return await _flush.Task.WaitAsync(cancellationToken);
        }
    }

    // Keep the first dispatch in flight past cancellation so the wait-only case never takes over.
    private sealed class HoldModelsCompletionHandler(HttpMessageHandler inner, Func<bool> holdNext, Task release)
        : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            bool hold = request.RequestUri?.AbsolutePath == MockEndpointMap.ModelsPath && holdNext();
            try
            {
                return await base.SendAsync(request, cancellationToken);
            }
            finally
            {
                if (hold)
                {
                    await release;
                }
            }
        }
    }
}
