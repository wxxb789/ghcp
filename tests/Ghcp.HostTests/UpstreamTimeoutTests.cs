using Ghcp.Features.UpstreamAdmission;
using Ghcp.MockUpstream;
using Microsoft.Extensions.DependencyInjection;
using static Ghcp.HostTests.RecoveryRouteProbe;

namespace Ghcp.HostTests;

public sealed class UpstreamTimeoutTests
{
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
}
