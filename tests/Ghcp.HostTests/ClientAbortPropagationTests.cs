using Ghcp.Features.UpstreamAdmission;
using Ghcp.MockUpstream;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static Ghcp.HostTests.RecoveryRouteProbe;

namespace Ghcp.HostTests;

public sealed class ClientAbortPropagationTests
{
    [Test, Timeout(10_000)]
    [Arguments(ChatPath)]
    [Arguments(MessagesPath)]
    [Arguments("/usage")]
    public async Task AbortBeforeHeadersCancelsUpstreamWithoutWritingAnError(string route, CancellationToken ct)
    {
        var observation = new AbortObserver(route);
        using var logs = new CapturingLoggerProvider();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: Clock(), modelsBody: Catalog,
            upstreamQueueConcurrency: 1, configureBuilder: builder =>
            {
                builder.Services.AddSingleton<IStartupFilter>(observation);
                builder.Logging.AddProvider(logs);
            });
        string wire = route == "/usage" ? MockEndpointMap.UsagePath : WirePath(route);
        MockScriptGate gate = app.Control.ScriptGate("abort-before-headers");
        app.Control.SetScript(wire, new MockScriptStep(Gate: "abort-before-headers"));
        using var client = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task<HttpResponseMessage> pending = route == "/usage"
            ? SendAsync(app, HttpMethod.Get, route, null, client.Token)
            : PostAsync(app, route, client.Token);
        try
        {
            await gate.Entered.WaitAsync(ct);
            await client.CancelAsync();
            await AssertNoResponseStartedAsync(pending, observation, ct);
            await gate.Cancelled.WaitAsync(ct);
            await AssertNoWarningAsync(logs);
            using HttpResponseMessage next = await PostAsync(app, ResponsesPath, ct);
            await Assert.That((int)next.StatusCode).IsEqualTo(200);
        }
        finally
        {
            gate.Release();
        }
    }

    [Test, Timeout(10_000)]
    public async Task AbortWhileQueuedRemovesWaiterAndDoesNotSendItLater(CancellationToken ct)
    {
        var queued = new AdmissionSignal(static e => e.Kind == AdmissionEventKind.Queued && e.EffectiveModel == MessagesSource);
        var rejected = new AdmissionSignal(static e => e.Kind == AdmissionEventKind.Rejected && e.EffectiveModel == MessagesSource);
        var observation = new AbortObserver(MessagesPath);
        await using TestApp app = await HostFixture.StartAsync(timeProvider: Clock(), modelsBody: Catalog,
            upstreamQueueConcurrency: 1, configureBuilder: builder =>
            {
                builder.Services.AddSingleton<IStartupFilter>(observation);
                builder.Services.AddSingleton<IUpstreamAdmissionObserver>(new AdmissionFanout(queued, rejected));
            });
        UpstreamAdmissionQueue queue = app.Services.GetRequiredService<UpstreamAdmissionQueue>();
        using AdmissionLease holder = await queue.AcquireAsync(new AdmissionRequest(EffectiveModel: Source), ct);
        using var client = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task<HttpResponseMessage> pending = PostAsync(app, MessagesPath, client.Token);
        await queued.Event.WaitAsync(ct);
        await client.CancelAsync();
        await AssertNoResponseStartedAsync(pending, observation, ct);
        AdmissionEvent removal = await rejected.Event.WaitAsync(ct);
        await Assert.That(removal.RequestSequence).IsEqualTo((await queued.Event.WaitAsync(ct)).RequestSequence);
        await Assert.That(removal.Pending).IsEqualTo(0);
        holder.Release();
        using HttpResponseMessage next = await PostAsync(app, ChatPath, ct);
        await Assert.That((int)next.StatusCode).IsEqualTo(200);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.MessagesPath)).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task AbortDuringBackoffPreventsRetryAndFallback(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        var observation = new AbortObserver(ChatPath);
        using var logs = new CapturingLoggerProvider();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, jitter: static () => 0.5,
            modelsBody: Catalog, overloadFallbacks: Fallback(), upstreamQueueConcurrency: 1, configureBuilder: builder =>
            {
                builder.Services.AddSingleton<IStartupFilter>(observation);
                builder.Logging.AddProvider(logs);
            });
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(retryAfter: null), new MockScriptStep());
        long checkpoint = clock.TimerSequence;
        using var client = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task<HttpResponseMessage> pending = PostAsync(app, ChatPath, client.Token);
        await clock.WaitForTimerAsync(TimeSpan.FromSeconds(1), checkpoint).WaitAsync(ct);
        logs.Records.Clear(); // The capacity retry has already been announced, before the abort.
        await client.CancelAsync();
        await AssertNoResponseStartedAsync(pending, observation, ct);
        clock.Advance(TimeSpan.FromSeconds(60));
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(1);
        await AssertNoWarningAsync(logs);
        using HttpResponseMessage next = await PostAsync(app, ChatPath, ct);
        await Assert.That((int)next.StatusCode).IsEqualTo(200);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(2);
    }

    [Test, Timeout(10_000)]
    [Arguments(ChatPath)]
    [Arguments(MessagesPath)]
    public async Task DisconnectAfterFirstFrameReleasesSlotWithoutErrorLog(string route, CancellationToken ct)
    {
        var observation = new AbortObserver(route);
        var queued = new AdmissionSignal(static e => e.Kind == AdmissionEventKind.Queued && e.EffectiveModel == Source);
        using var logs = new CapturingLoggerProvider();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: Clock(), modelsBody: Catalog,
            upstreamQueueConcurrency: 1, configureBuilder: builder =>
            {
                builder.Services.AddSingleton<IStartupFilter>(observation);
                builder.Services.AddSingleton<IUpstreamAdmissionObserver>(queued);
                builder.Logging.AddProvider(logs);
            });
        string prefix = await FirstFrameAsync(app, route, ct);
        MockScriptGate gate = app.Control.ScriptGate("abort-after-frame");
        app.Control.SetScript(WirePath(route), new MockScriptStep(Headers: Headers("Content-Type", "text/event-stream"),
            Body: prefix, AfterBodyGate: "abort-after-frame"));
        try
        {
            Task<HttpResponseMessage> waiting;
            using (HttpResponseMessage response = await PostAsync(app, route, ct, BodyFor(route, ",\"stream\":true")))
            {
                await Assert.That((int)response.StatusCode).IsEqualTo(200);
                using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));
                await Assert.That(await ReadFrameAsync(reader, ct)).IsEqualTo(prefix);
                await gate.Entered.WaitAsync(ct);
                waiting = PostAsync(app, ResponsesPath, ct);
                await queued.Event.WaitAsync(ct);
                await Assert.That(app.Control.GetPathCount(MockEndpointMap.ResponsesPath)).IsEqualTo(0);
            }

            await gate.Cancelled.WaitAsync(ct);
            await Assert.That(await observation.ResponseStarted.WaitAsync(ct)).IsTrue();
            await AssertNoWarningAsync(logs);
            using HttpResponseMessage next = await waiting.WaitAsync(ct);
            await Assert.That((int)next.StatusCode).IsEqualTo(200);
        }
        finally
        {
            gate.Release();
        }
    }

    [Test, Timeout(10_000)]
    public async Task AbortDuringFallbackCancelsItAndFreesSlot(CancellationToken ct)
    {
        var observation = new AbortObserver(ChatPath);
        using var logs = new CapturingLoggerProvider();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: Clock(), jitter: static () => 0,
            modelsBody: Catalog, overloadFallbacks: Fallback(), upstreamQueueConcurrency: 1, upstreamQueueMaxRetries: 0,
            configureBuilder: builder =>
            {
                builder.Services.AddSingleton<IStartupFilter>(observation);
                builder.Logging.AddProvider(logs);
            });
        MockScriptGate gate = app.Control.ScriptGate("cancel-fallback");
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(), new MockScriptStep(Gate: "cancel-fallback"));
        using var client = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task<HttpResponseMessage> pending = PostAsync(app, ChatPath, client.Token);
        try
        {
            await gate.Entered.WaitAsync(ct);
            await client.CancelAsync();
            await AssertNoResponseStartedAsync(pending, observation, ct);
            await gate.Cancelled.WaitAsync(ct);
            await AssertNoWarningAsync(logs);
            await Assert.That(app.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(2);
            using HttpResponseMessage next = await PostAsync(app, ResponsesPath, ct);
            await Assert.That((int)next.StatusCode).IsEqualTo(200);
        }
        finally
        {
            gate.Release();
        }
    }

    [Test, Timeout(10_000)]
    public async Task AbortOnTheCapacityResponsePreventsTheFallbackDispatch(CancellationToken ct)
    {
        var observation = new AbortObserver(ChatPath);
        using var client = new CancellationTokenSource();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: Clock(), jitter: static () => 0, modelsBody: Catalog, overloadFallbacks: Fallback(),
            upstreamQueueConcurrency: 1, upstreamQueueMaxRetries: 0,
            configureBuilder: builder => builder.Services.AddSingleton<IStartupFilter>(observation),
            wrapPrimary: inner =>
            {
                var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
                return new DelegateHttpHandler(async (request, token) =>
                {
                    HttpResponseMessage response = await invoker.SendAsync(request, token);
                    if (request.RequestUri?.AbsolutePath == MockEndpointMap.ChatPath)
                    {
                        // The client hangs up on the terminal 529 before the fallback is dispatched.
                        client.Cancel();
                    }

                    return response;
                });
            });
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity());
        UpstreamAdmissionQueue queue = app.Services.GetRequiredService<UpstreamAdmissionQueue>();

        Task<HttpResponseMessage> pending = PostAsync(app, ChatPath, client.Token);

        // Observe the refused request first so TestServer cannot synthesize a response for a body pipe
        // the client already closed, then assert the fallback never reached the wire: the count is what
        // proves it, so it must run after the request has settled instead of behind a start flag.
        bool started = await observation.ResponseStarted.WaitAsync(ct);
        try
        {
            (await pending.WaitAsync(ct)).Dispose();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // The transport can also acknowledge the client disconnect by canceling the send.
        }

        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(1);
        await Assert.That(started).IsFalse();
        await Assert.That(queue.Snapshot().Active).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    [Arguments(ChatPath, "io")]
    [Arguments(ChatPath, "aborted")]
    [Arguments("/v1/responses/resp_bad", "io")]
    [Arguments("/v1/responses/resp_bad", "aborted")]
    [Arguments("/usage", "io")]
    [Arguments("/usage", "aborted")]
    [Arguments("/models", "io")]
    [Arguments("/models", "aborted")]
    public async Task DisconnectDuringBodyReadAbortsWithoutErrorResponse(string route, string fault, CancellationToken ct)
    {
        var observation = new AbortObserver(route);
        string wire = WirePath(route);
        var bodyStarted = new TaskCompletionSource<FaultingBodyContent>(TaskCreationOptions.RunContinuationsAsynchronously);
        int faultModels = 0;
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: Clock(),
            modelsBody: route == "/models" ? """{"data":[]}""" : Catalog,
            upstreamQueueConcurrency: 1,
            configureBuilder: builder => builder.Services.AddSingleton<IStartupFilter>(observation),
            wrapPrimary: FaultBodyAt(wire, fault, bodyStarted,
                () => wire != MockEndpointMap.ModelsPath || Volatile.Read(ref faultModels) != 0));
        if (wire == MockEndpointMap.ModelsPath)
        {
            Volatile.Write(ref faultModels, 1);
        }

        UpstreamAdmissionQueue queue = app.Services.GetRequiredService<UpstreamAdmissionQueue>();
        using var client = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task<HttpResponseMessage> pending = SendRouteAsync(app, route, client.Token);
        FaultingBodyContent body = await bodyStarted.Task.WaitAsync(ct);
        await body.Started.WaitAsync(ct);
        await client.CancelAsync();
        await AssertNoResponseStartedAsync(pending, observation, ct);
        await Assert.That(queue.Snapshot().Active).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TranslatedMessagesAbortDuringFallbackCancelsItAndFreesSlot(bool stream, CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        var observation = new AbortObserver(MessagesPath);
        using var logs = new CapturingLoggerProvider();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, jitter: static () => 0,
            modelsBody: Catalog, overloadFallbacks: Fallback(TranslatedMessagesSource, TranslatedMessagesTarget),
            upstreamQueueConcurrency: 1, upstreamQueueMaxRetries: 0, configureBuilder: builder =>
            {
                builder.Services.AddSingleton<IStartupFilter>(observation);
                builder.Logging.AddProvider(logs);
            });
        MockScriptGate gate = app.Control.ScriptGate("cancel-translated-fallback");
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(retryAfter: null), new MockScriptStep(Gate: "cancel-translated-fallback"));
        using var client = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task<HttpResponseMessage> pending = PostAsync(app, MessagesPath, client.Token,
            Messages(TranslatedMessagesSource, stream ? ",\"stream\":true" : string.Empty));
        try
        {
            await gate.Entered.WaitAsync(ct);
            await client.CancelAsync();
            await AssertNoResponseStartedAsync(pending, observation, ct);
            await gate.Cancelled.WaitAsync(ct);
            await AssertNoWarningAsync(logs);
            await Assert.That(app.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(2);
            using HttpResponseMessage next = await PostAsync(app, ResponsesPath, ct);
            await Assert.That((int)next.StatusCode).IsEqualTo(200);
        }
        finally
        {
            gate.Release();
        }
    }

    private static async Task AssertNoResponseStartedAsync(
        Task<HttpResponseMessage> pending, AbortObserver observation, CancellationToken ct)
    {
        // Inspect the server before TestServer can synthesize a default response with a broken body pipe.
        await Assert.That(await observation.ResponseStarted.WaitAsync(ct)).IsFalse();
        try
        {
            using HttpResponseMessage response = await pending.WaitAsync(ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // The transport can also acknowledge the client disconnect by canceling the send.
        }
    }

    private static async Task AssertNoWarningAsync(CapturingLoggerProvider logs) =>
        await Assert.That(logs.Records.Where(static row => row.Level >= LogLevel.Warning).Select(static row => row.Message).ToArray()).IsEmpty();

    private sealed class AbortObserver(string path) : IStartupFilter
    {
        private readonly TaskCompletionSource<bool> _responseStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Task<bool> ResponseStarted => _responseStarted.Task;

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, step) =>
            {
                try
                {
                    await step(context);
                }
                finally
                {
                    if (context.Request.Path.Value == path && context.RequestAborted.IsCancellationRequested)
                    {
                        _responseStarted.TrySetResult(context.Response.HasStarted);
                    }
                }
            });
            next(app);
        };
    }

    private sealed class AdmissionFanout(IUpstreamAdmissionObserver first, IUpstreamAdmissionObserver second) : IUpstreamAdmissionObserver
    {
        public void OnEvent(AdmissionEvent admissionEvent)
        {
            first.OnEvent(admissionEvent);
            second.OnEvent(admissionEvent);
        }
    }
}
