using System.Buffers;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.ModelsList;
using Ghcp.Features.UpstreamAdmission;
using Ghcp.Hosting;
using Ghcp.Kernel.Wire;
using Ghcp.MockUpstream;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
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
    [Arguments(ChatPath, "io")]
    [Arguments(ChatPath, "aborted")]
    [Arguments(ChatPath, "disposed")]
    [Arguments(ChatPath, "reset"), Arguments(MessagesPath, "reset")]
    [Arguments("/v1/responses/resp_bad", "io")]
    [Arguments("/v1/responses/resp_bad", "aborted")]
    [Arguments("/v1/responses/resp_bad", "disposed")]
    [Arguments("/v1/responses/resp_bad", "reset")]
    [Arguments("/usage", "io")]
    [Arguments("/usage", "aborted")]
    [Arguments("/usage", "disposed")]
    [Arguments("/models", "io")]
    [Arguments("/models", "aborted")]
    [Arguments("/models", "disposed"), Arguments("/models", "reset")]
    public async Task TotalDeadlineDuringBodyReadMapsTo504(string route, string fault, CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        string wire = WirePath(route);
        var bodyStarted = new TaskCompletionSource<FaultingBodyContent>(TaskCreationOptions.RunContinuationsAsynchronously);
        int faultModels = 0;
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            modelsBody: route == "/models" ? """{"data":[]}""" : Catalog,
            upstreamTimeoutSeconds: 3,
            wrapPrimary: FaultBodyAt(wire, fault, bodyStarted,
                () => wire != MockEndpointMap.ModelsPath || Volatile.Read(ref faultModels) != 0));
        if (wire == MockEndpointMap.ModelsPath)
        {
            Volatile.Write(ref faultModels, 1);
        }

        Task<HttpResponseMessage> pending = SendRouteAsync(app, route, ct);
        FaultingBodyContent body = await bodyStarted.Task.WaitAsync(ct);
        await body.Started.WaitAsync(ct);
        clock.Advance(TimeSpan.FromSeconds(3));
        using HttpResponseMessage response = await pending.WaitAsync(ct);
        await ErrorAsync(response, 504, "timeout_error", TimeoutMessage, ct, anthropic: route == MessagesPath);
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
    public async Task SharedDeadlineWhileFallbackIsQueuedPreservesSourceError(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        var fallbackQueued = new AdmissionSignal(static e => e.Kind == AdmissionEventKind.Queued && e.EffectiveModel == Target);
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog,
            upstreamTimeoutSeconds: 3, upstreamQueueConcurrency: 1, upstreamQueueMaxRetries: 0,
            overloadFallbacks: Fallback(), configureBuilder: builder =>
                builder.Services.AddSingleton<IUpstreamAdmissionObserver>(fallbackQueued));
        UpstreamAdmissionQueue queue = app.Services.GetRequiredService<UpstreamAdmissionQueue>();
        MockScriptGate source = app.Control.ScriptGate("hold-source-capacity-response");
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(retryAfter: "30") with { Gate = "hold-source-capacity-response" });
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
            await ErrorAsync(response, 529, "overloaded_error", "source busy", ct, retryAfter: "30");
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
        await Assert.That(writer.FlushToken.CanBeCanceled).IsTrue();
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
    [Arguments(ChatPath)]
    [Arguments(MessagesPath)]
    [Arguments(ResponsesPath)]
    public async Task TotalDeadlineUnderKestrelFlowControlTerminatesConnection(string route, CancellationToken ct)
    {
        const int streamWindow = 65_535;
        ObservingFakeTimeProvider clock = Clock();
        string firstFrame = TextFrame(route, "first");
        string blockedFrame = TextFrame(route, new string('x', 2 * streamWindow));
        await using HostMockServer mock = await HostMockServer.StartAsync();
        mock.Control.SetModelsBody(Catalog);
        MockScriptGate gate = mock.Control.ScriptGate("hold-after-backpressured-frame");
        mock.Control.SetScript(WirePath(route), new MockScriptStep(Headers: Headers("Content-Type", "text/event-stream"),
            Body: firstFrame + blockedFrame, AfterBodyGate: "hold-after-backpressured-frame"));

        var pendingFlush = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pipelineReturned = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using WebApplication app = await GhcpApplication.CreateAsync(new GhcpRuntimeOptions
        {
            Port = 0,
            GitHubToken = MockCredentials.GitHubToken,
            GitHubApiBaseUrl = new Uri(mock.Url),
            TimeProvider = clock,
            UpstreamTimeoutSeconds = 3,
            UpstreamQueueConcurrency = 1,
            ConsoleOut = TextWriter.Null,
            ConsoleError = TextWriter.Null,
            ConfigureSocketsHandler = OutboundGuard.Configure,
        }, builder => builder.WebHost.ConfigureKestrel(server =>
        {
            server.Listen(IPAddress.Loopback, 0, listen => listen.Protocols = HttpProtocols.Http2);
            server.Limits.MinResponseDataRate = null;
        }), ct);

        app.Use(async (context, next) =>
        {
            var body = context.Features.GetRequiredFeature<IHttpResponseBodyFeature>();
            context.Features.Set<IHttpResponseBodyFeature>(new ObservedBodyFeature(body, pendingFlush));
            try
            {
                await next(context);
                pipelineReturned.TrySetResult(true);
            }
            finally
            {
                context.Features.Set(body);
            }
        });

        await app.StartAsync(ct);
        string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        var handler = new SocketsHttpHandler { UseProxy = false, InitialHttp2StreamWindowSize = streamWindow };
        OutboundGuard.Configure(handler);
        using var client = new HttpClient(handler) { BaseAddress = new Uri(address) };
        using var request = new HttpRequestMessage(HttpMethod.Post, route)
        {
            Version = HttpVersion.Version20,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Content = new StringContent(BodyFor(route, ",\"stream\":true"), Encoding.UTF8, "application/json"),
        };

        try
        {
            using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));
            await Assert.That(await ReadFrameAsync(reader, ct)).IsEqualTo(firstFrame);
            await Assert.That(await pendingFlush.Task.WaitAsync(ct)).IsTrue();
            await gate.Entered.WaitAsync(ct);
            UpstreamAdmissionQueue queue = app.Services.GetRequiredService<UpstreamAdmissionQueue>();
            await Assert.That(queue.Snapshot().Active).IsEqualTo(1);

            // Withhold HTTP/2 window updates by not consuming the second frame. The deadline
            // unwinds the producer, releases the exchange, and aborts the stalled response so
            // Kestrel terminates the stream without the client closing its side first.
            clock.Advance(TimeSpan.FromSeconds(3));
            await Assert.That(await pipelineReturned.Task.WaitAsync(ct)).IsTrue();
            await gate.Cancelled.WaitAsync(ct);
            await Assert.That(queue.Snapshot().Active).IsEqualTo(0);

            string? trailing = null;
            Exception? failure = null;
            try
            {
                trailing = await reader.ReadToEndAsync(ct)
                    .WaitAsync(TimeSpan.FromSeconds(5), TimeProvider.System, ct);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                failure = error;
            }

            await Assert.That(failure is IOException).IsTrue()
                .Because($"failure={failure?.GetType().FullName ?? "none"}");
            await Assert.That(trailing).IsNull();
        }
        finally
        {
            gate.Release();
        }
    }

    [Test, Timeout(10_000)]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TranslatedMessagesFallbackSharesOriginalDeadline(bool stream, CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, jitter: static () => 0,
            modelsBody: Catalog, overloadFallbacks: Fallback(TranslatedMessagesSource, TranslatedMessagesTarget),
            upstreamTimeoutSeconds: 3, upstreamQueueMaxRetries: 0);
        MockScriptGate source = app.Control.ScriptGate("translated-source-deadline");
        MockScriptGate fallback = app.Control.ScriptGate("translated-fallback-deadline");
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(retryAfter: null) with { Gate = "translated-source-deadline" },
            new MockScriptStep(Gate: "translated-fallback-deadline"));
        Task<HttpResponseMessage> pending = PostAsync(app, MessagesPath, ct,
            Messages(TranslatedMessagesSource, stream ? ",\"stream\":true" : string.Empty));
        try
        {
            await source.Entered.WaitAsync(ct);
            clock.Advance(TimeSpan.FromSeconds(2));
            source.Release();
            await fallback.Entered.WaitAsync(ct);
            clock.Advance(TimeSpan.FromSeconds(1));
            using HttpResponseMessage response = await pending.WaitAsync(ct);
            await ErrorAsync(response, 504, "timeout_error", TimeoutMessage, ct, anthropic: true);
            await fallback.Cancelled.WaitAsync(ct);
            await Assert.That(app.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(2);
        }
        finally
        {
            source.Release();
            fallback.Release();
        }
    }

    [Test, Timeout(10_000)]
    public async Task TranslatedMessagesDeadlineCancelsAFlushStalledAfterTheFirstFrame(CancellationToken ct)
    {
        const string firstFrame = "data: {\"id\":\"c\",\"model\":\"served\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"ok\"}}]}\n\n";
        ObservingFakeTimeProvider clock = Clock();
        FrameStream upstream = null!;
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog,
            upstreamTimeoutSeconds: 3, upstreamQueueConcurrency: 1, wrapPrimary: inner =>
            {
                var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
                return new DelegateHttpHandler((request, token) => request.RequestUri?.AbsolutePath == MockEndpointMap.ChatPath
                    ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(upstream) })
                    : invoker.SendAsync(request, token));
            });
        upstream = new FrameStream(Encoding.UTF8.GetBytes(firstFrame));

        var writer = new BackpressuredWriter();
        var context = new DefaultHttpContext { RequestAborted = ct };
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(
            Messages(TranslatedMessagesSource, ",\"stream\":true")));
        context.Features.Set<IHttpResponseBodyFeature>(new BackpressuredBodyFeature(writer));
        GenerativePipelineRunner runner = app.Services.GetRequiredService<GenerativePipelineRunner>();
        UpstreamAdmissionQueue queue = app.Services.GetRequiredService<UpstreamAdmissionQueue>();
        Task<PatchOutcome?> pending = runner.ExecuteAsync(context, ClientProtocol.AnthropicMessages, ct);
        await writer.Blocked.WaitAsync(ct);
        await Assert.That(writer.FlushToken.CanBeCanceled).IsTrue();
        await Assert.That(writer.CommittedFrame).Contains("event: message_start");
        await Assert.That(queue.Snapshot().Active).IsEqualTo(1);

        clock.Advance(TimeSpan.FromSeconds(3));
        PatchOutcome? outcome = await pending.WaitAsync(ct)
            ?? throw new InvalidOperationException("the translated stream did not produce an outcome.");
        await Assert.That(outcome.Effects.Contains("stream_upstream_failed")).IsTrue();
        await Assert.That(context.Response.StatusCode).IsEqualTo(200);
        await Assert.That(writer.Flushes).IsEqualTo(2);
        await Assert.That(upstream.CanRead).IsFalse();
        await Assert.That(queue.Snapshot().Active).IsEqualTo(0);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task TranslatedMessagesDeadlineUnderDefaultKestrelTerminatesStalledConnection(CancellationToken ct)
    {
        const string firstFrame = "data: {\"id\":\"c\",\"model\":\"served\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"ok\"}}]}\n\n";
        string blockedFrame = "data: {\"id\":\"c\",\"model\":\"served\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\""
            + new string('x', 32 * 65_535) + "\"}}]}\n\n";
        ObservingFakeTimeProvider clock = Clock();
        await using HostMockServer mock = await HostMockServer.StartAsync();
        mock.Control.SetModelsBody(Catalog);
        MockScriptGate gate = mock.Control.ScriptGate("hold-translated-http1-body");
        mock.Control.SetScript(MockEndpointMap.ChatPath, new MockScriptStep(
            Headers: Headers("Content-Type", "text/event-stream"), Body: firstFrame + blockedFrame,
            AfterBodyGate: "hold-translated-http1-body"));

        var pendingFlush = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pipelineReturned = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int port = HostFixture.FindFreePort();
        await using WebApplication app = await GhcpApplication.CreateAsync(new GhcpRuntimeOptions
        {
            Host = "127.0.0.1",
            Port = port,
            GitHubToken = MockCredentials.GitHubToken,
            GitHubApiBaseUrl = new Uri(mock.Url),
            TimeProvider = clock,
            UpstreamTimeoutSeconds = 3,
            UpstreamQueueConcurrency = 1,
            ConsoleOut = TextWriter.Null,
            ConsoleError = TextWriter.Null,
            ConfigureSocketsHandler = OutboundGuard.Configure,
        }, configureBuilder: null, ct);
        app.Use(async (context, next) =>
        {
            var body = context.Features.GetRequiredFeature<IHttpResponseBodyFeature>();
            context.Features.Set<IHttpResponseBodyFeature>(new ObservedBodyFeature(body, pendingFlush));
            try
            {
                await next(context);
                pipelineReturned.TrySetResult(true);
            }
            finally
            {
                context.Features.Set(body);
            }
        });
        await app.StartAsync(ct);
        UpstreamAdmissionQueue queue = app.Services.GetRequiredService<UpstreamAdmissionQueue>();

        using var tcp = new TcpClient { ReceiveBufferSize = 4096, NoDelay = true };
        try
        {
            await tcp.ConnectAsync(IPAddress.Loopback, port, ct);
            using NetworkStream stream = tcp.GetStream();
            byte[] body = Encoding.UTF8.GetBytes(
                Messages(TranslatedMessagesSource, ",\"stream\":true"));
            string headers = $"POST /v1/messages HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n"
                + "Content-Type: application/json\r\n"
                + $"Content-Length: {body.Length}\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), ct);
            await stream.WriteAsync(body, ct);
            await stream.FlushAsync(ct);
            await Assert.That(await pendingFlush.Task.WaitAsync(ct)).IsTrue();
            await Assert.That(queue.Snapshot().Active).IsEqualTo(1);

            // The client never drains its receive window. The deadline unwinds the producer,
            // releases admission, and aborts the response so Kestrel closes the stalled socket.
            clock.Advance(TimeSpan.FromSeconds(3));
            await Assert.That(await pipelineReturned.Task.WaitAsync(ct)).IsTrue();
            await Assert.That(queue.Snapshot().Active).IsEqualTo(0);

            using var received = new MemoryStream();
            byte[] buffer = new byte[4096];
            bool closed = false;
            bool completed = false;
            try
            {
                while (true)
                {
                    int read = await stream.ReadAsync(buffer, ct).AsTask()
                        .WaitAsync(TimeSpan.FromSeconds(5), TimeProvider.System, ct);
                    if (read == 0)
                    {
                        closed = true;
                        break;
                    }

                    received.Write(buffer, 0, read);
                    if (EndsWithChunkTerminator(received))
                    {
                        completed = true;
                        break;
                    }
                }
            }
            catch (Exception error) when (error is IOException or SocketException)
            {
                closed = true;
            }

            // The deadline must reset the stalled transport: a clean `0\r\n\r\n` terminator would
            // mean Kestrel completed a response the deadline was supposed to abort, and a hang
            // would mean the producer never unwound.
            await Assert.That(closed).IsTrue();
            await Assert.That(completed).IsFalse();
            await Assert.That(EndsWithChunkTerminator(received)).IsFalse();
        }
        finally
        {
            gate.Release();
            tcp.Dispose();
        }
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
        await Assert.That(writer.FlushToken.CanBeCanceled).IsTrue();
        clientAbort.Cancel();
        try
        {
            await pending.WaitAsync(ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
        }

        await Assert.That(writer.FlushToken.IsCancellationRequested).IsTrue();
        await Assert.That(pending.IsCanceled).IsTrue();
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

    private static string TextFrame(string route, string text) => route switch
    {
        ChatPath => $$$"""data: {"choices":[{"index":0,"delta":{"content":"{{{text}}}"}}]}""" + "\n\n",
        MessagesPath => "event: content_block_delta\n"
            + $$$"""data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"{{{text}}}"}}""" + "\n\n",
        ResponsesPath => "event: response.output_text.delta\n"
            + $$$"""data: {"type":"response.output_text.delta","delta":"{{{text}}}"}""" + "\n\n",
        _ => throw new ArgumentException($"Unknown generative route: {route}", nameof(route)),
    };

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
        public CancellationToken FlushToken { get; private set; }
        public int Flushes { get; private set; }
        public string? CommittedFrame { get; private set; }
        public string BufferedFrames => Encoding.UTF8.GetString(_buffer.WrittenSpan);

        public override void Advance(int bytes) => _buffer.Advance(bytes);
        public override Memory<byte> GetMemory(int sizeHint = 0) => _buffer.GetMemory(sizeHint);
        public override Span<byte> GetSpan(int sizeHint = 0) => _buffer.GetSpan(sizeHint);
        public override void CancelPendingFlush() => _flush.TrySetResult(new FlushResult(isCanceled: true, isCompleted: false));
        public override void Complete(Exception? exception = null) { }

        public override async ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default)
        {
            if (++Flushes == 1)
            {
                CommittedFrame = BufferedFrames;
                return new FlushResult(isCanceled: false, isCompleted: false);
            }

            FlushToken = cancellationToken;
            _blocked.TrySetResult();
            return await _flush.Task.WaitAsync(cancellationToken);
        }
    }

    private sealed class ObservedBodyFeature(IHttpResponseBodyFeature inner, TaskCompletionSource<bool> pendingFlush)
        : IHttpResponseBodyFeature
    {
        public Stream Stream => inner.Stream;
        public PipeWriter Writer { get; } = new ObservedWriter(inner.Writer, pendingFlush);
        public void DisableBuffering() => inner.DisableBuffering();
        public Task StartAsync(CancellationToken cancellationToken = default) => inner.StartAsync(cancellationToken);
        public Task CompleteAsync() => inner.CompleteAsync();
        public Task SendFileAsync(string path, long offset, long? count, CancellationToken cancellationToken = default) =>
            inner.SendFileAsync(path, offset, count, cancellationToken);
    }

    private sealed class ObservedWriter(PipeWriter inner, TaskCompletionSource<bool> pendingFlush) : PipeWriter
    {
        private int _flushes;

        public override void Advance(int bytes) => inner.Advance(bytes);
        public override Memory<byte> GetMemory(int sizeHint = 0) => inner.GetMemory(sizeHint);
        public override Span<byte> GetSpan(int sizeHint = 0) => inner.GetSpan(sizeHint);
        public override void CancelPendingFlush() => inner.CancelPendingFlush();
        public override void Complete(Exception? exception = null) => inner.Complete(exception);

        public override ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default)
        {
            ValueTask<FlushResult> flush = inner.FlushAsync(cancellationToken);
            if (++_flushes == 2)
            {
                pendingFlush.TrySetResult(!flush.IsCompleted);
            }

            return flush;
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
