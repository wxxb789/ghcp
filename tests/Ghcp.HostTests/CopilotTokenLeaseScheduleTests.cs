using System.Net;
using System.Text;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.UpstreamCredentials;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.HostTests;

public sealed class CopilotTokenLeaseScheduleTests
{
    private static readonly Uri GitHubApiBase = new("https://github.api.test/");

    [Test, Timeout(10_000)]
    public async Task OnDemandRefreshWithShorterLeaseResetsScheduledRefreshTimer(CancellationToken ct)
    {
        var clock = new ObservingFakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        int exchanges = 0;
        var exchange3 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var handler = new DelegateHttpHandler((_, _) =>
        {
            int n = Interlocked.Increment(ref exchanges);
            if (n == 3)
            {
                exchange3.TrySetResult();
            }

            int refreshIn = n == 2 ? 120 : 1500;
            long exp = clock.GetUtcNow().AddSeconds(3600).ToUnixTimeSeconds();
            return Task.FromResult(JsonResponse(
                $"{{\"token\":\"mock-copilot-token-{n:D4}\",\"expires_at\":{exp},\"refresh_in\":{refreshIn},\"endpoints\":{{\"api\":\"https://copilot.api.test\"}}}}"));
        });

        (CopilotBearerSource source, ServiceProvider sp) = CreateSource(handler, clock);
        await using (sp)
        await using (source)
        {
            long initialSequence = clock.TimerSequence;
            await source.InitializeAsync(ct);
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(1440), initialSequence);

            clock.Advance(TimeSpan.FromSeconds(60));
            await YieldAsync();
            await Assert.That(Volatile.Read(ref exchanges)).IsEqualTo(1);

            long beforeOnDemandSequence = clock.TimerSequence;
            UpstreamBearer? refreshed = await source.RefreshAfterUnauthorizedAsync(ct);
            await Assert.That(refreshed?.Token).IsEqualTo("mock-copilot-token-0002");
            await Assert.That(Volatile.Read(ref exchanges)).IsEqualTo(2);
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(60), beforeOnDemandSequence);

            clock.Advance(TimeSpan.FromSeconds(59));
            await YieldAsync();
            await Assert.That(Volatile.Read(ref exchanges)).IsEqualTo(2);

            clock.Advance(TimeSpan.FromSeconds(1));
            await exchange3.Task.WaitAsync(ct);
            await WaitUntilAsync(async () => (await source.GetBearerAsync(ct)).Token == "mock-copilot-token-0003", ct);
        }
    }

    [Test, Timeout(10_000)]
    public async Task OnDemandLeaseCompletedDuringScheduledRefreshKeepsItsSchedule(CancellationToken ct)
    {
        var clock = new ObservingFakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        int exchanges = 0;
        var scheduledStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scheduledGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exchange4 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var handler = new DelegateHttpHandler(async (_, _) =>
        {
            int n = Interlocked.Increment(ref exchanges);
            if (n == 2)
            {
                scheduledStarted.TrySetResult();
                await scheduledGate.Task;
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }

            if (n == 4)
            {
                exchange4.TrySetResult();
            }

            int refreshIn = n switch
            {
                1 => 40,
                3 => 120,
                _ => 1500,
            };
            long exp = clock.GetUtcNow().AddSeconds(3600).ToUnixTimeSeconds();
            return JsonResponse(
                $"{{\"token\":\"mock-copilot-token-{n:D4}\",\"expires_at\":{exp},\"refresh_in\":{refreshIn},\"endpoints\":{{\"api\":\"https://copilot.api.test\"}}}}");
        });

        (CopilotBearerSource source, ServiceProvider sp) = CreateSource(handler, clock);
        await using (sp)
        await using (source)
        {
            long initialSequence = clock.TimerSequence;
            await source.InitializeAsync(ct);
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(30), initialSequence);

            clock.Advance(TimeSpan.FromSeconds(30));
            await scheduledStarted.Task.WaitAsync(ct);

            UpstreamBearer? refreshed = await source.RefreshAfterUnauthorizedAsync(ct);
            await Assert.That(refreshed?.Token).IsEqualTo("mock-copilot-token-0003");
            await Assert.That(Volatile.Read(ref exchanges)).IsEqualTo(3);

            long afterOnDemandSequence = clock.TimerSequence;
            scheduledGate.TrySetResult();
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(60), afterOnDemandSequence);
            await WaitUntilAsync(async () => (await source.GetBearerAsync(ct)).Token == "mock-copilot-token-0003", ct);

            clock.Advance(TimeSpan.FromSeconds(59));
            await YieldAsync();
            await Assert.That(Volatile.Read(ref exchanges)).IsEqualTo(3);

            clock.Advance(TimeSpan.FromSeconds(1));
            await exchange4.Task.WaitAsync(ct);
            await WaitUntilAsync(async () => (await source.GetBearerAsync(ct)).Token == "mock-copilot-token-0004", ct);
            await Assert.That(Volatile.Read(ref exchanges)).IsEqualTo(4);
        }
    }

    [Test, Timeout(10_000)]
    public async Task AScheduleTimerRegisteredAfterAClockJumpFiresImmediately(CancellationToken ct)
    {
        var clock = new JumpingFakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        int exchanges = 0;
        var secondExchange = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var handler = new DelegateHttpHandler((_, _) =>
        {
            int n = Interlocked.Increment(ref exchanges);
            if (n == 2)
            {
                secondExchange.TrySetResult();
            }

            long exp = clock.GetUtcNow().AddSeconds(3600).ToUnixTimeSeconds();
            return Task.FromResult(JsonResponse(
                $"{{\"token\":\"mock-copilot-token-{n:D4}\",\"expires_at\":{exp},\"refresh_in\":1500,\"endpoints\":{{\"api\":\"https://copilot.api.test\"}}}}"));
        });

        (CopilotBearerSource source, ServiceProvider sp) = CreateSource(handler, clock);
        await using (sp)
        await using (source)
        {
            // The loop computes the 1440 s delay, then this jump lands before the timer is registered.
            clock.JumpWhenCreatingTimerOf(TimeSpan.FromSeconds(1440), TimeSpan.FromSeconds(1440));
            await source.InitializeAsync(ct);

            await secondExchange.Task.WaitAsync(ct);
            await WaitUntilAsync(async () => (await source.GetBearerAsync(ct)).Token == "mock-copilot-token-0002", ct);
            await Assert.That(Volatile.Read(ref exchanges)).IsEqualTo(2);
        }
    }

    [Test, Timeout(10_000)]
    public async Task UnexpectedScheduledRefreshExceptionRetriesAtFailureDelayAndLogsWithoutTokens(CancellationToken ct)
    {
        var clock = new ObservingFakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        var logProvider = new CapturingLoggerProvider();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(b =>
        {
            b.SetMinimumLevel(LogLevel.Trace);
            b.AddProvider(logProvider);
        });

        int exchanges = 0;
        var secondExchange = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thirdExchange = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var handler = new DelegateHttpHandler((_, _) =>
        {
            int n = Interlocked.Increment(ref exchanges);
            if (n == 1)
            {
                long exp = clock.GetUtcNow().AddSeconds(3600).ToUnixTimeSeconds();
                return Task.FromResult(JsonResponse(
                    $"{{\"token\":\"mock-copilot-token-0001\",\"expires_at\":{exp},\"refresh_in\":120,\"endpoints\":{{\"api\":\"https://copilot.api.test\"}}}}"));
            }

            if (n == 2)
            {
                secondExchange.TrySetResult();
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ThrowingContent() });
            }

            thirdExchange.TrySetResult();
            long exp3 = clock.GetUtcNow().AddSeconds(3600).ToUnixTimeSeconds();
            return Task.FromResult(JsonResponse(
                $"{{\"token\":\"mock-copilot-token-0003\",\"expires_at\":{exp3},\"refresh_in\":1500,\"endpoints\":{{\"api\":\"https://copilot.api.test\"}}}}"));
        });

        (CopilotBearerSource source, ServiceProvider sp) = CreateSource(handler, clock, loggerFactory);
        await using (sp)
        await using (source)
        {
            long initialSequence = clock.TimerSequence;
            await source.InitializeAsync(ct);
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(60), initialSequence);

            clock.Advance(TimeSpan.FromSeconds(60));
            await secondExchange.Task.WaitAsync(ct);
            await WaitUntilAsync(
                () => Task.FromResult(logProvider.Messages.Any(m => m.Contains("Scheduled Copilot token refresh failed", StringComparison.Ordinal))),
                ct);
            await Assert.That((await source.GetBearerAsync(ct)).Token).IsEqualTo("mock-copilot-token-0001");
            await clock.WaitForTimerAsync(CopilotBearerSource.FailureRetryDelay, initialSequence);

            clock.Advance(TimeSpan.FromSeconds(44));
            await YieldAsync();
            await Assert.That(Volatile.Read(ref exchanges)).IsEqualTo(2);

            clock.Advance(TimeSpan.FromSeconds(1));
            await thirdExchange.Task.WaitAsync(ct);
            await WaitUntilAsync(async () => (await source.GetBearerAsync(ct)).Token == "mock-copilot-token-0003", ct);

            string allLogs = string.Join("\n", logProvider.Messages);
            await Assert.That(allLogs.Contains("unexpected InvalidOperationException", StringComparison.Ordinal)).IsTrue();
            await Assert.That(allLogs.Contains("ghu_FAKE_github_0001", StringComparison.Ordinal)).IsFalse();
            await Assert.That(allLogs.Contains("mock-copilot-token-0001", StringComparison.Ordinal)).IsFalse();
            await Assert.That(allLogs.Contains("mock-copilot-token-0003", StringComparison.Ordinal)).IsFalse();
        }
    }

    private static (CopilotBearerSource Source, ServiceProvider Provider) CreateSource(
        HttpMessageHandler handler,
        TimeProvider timeProvider,
        ILoggerFactory? loggerFactory = null)
    {
        var services = new ServiceCollection();
        CopilotHttpClientSetup.AddGitHubClient(services, () => handler);
        CopilotHttpClientSetup.AddCopilotClient(services, () => handler);
        if (loggerFactory is not null)
        {
            services.AddSingleton(loggerFactory);
            services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        }
        else
        {
            services.AddLogging();
        }

        ServiceProvider sp = services.BuildServiceProvider();
        var source = new CopilotBearerSource(
            GitHubApiBase,
            "ghu_FAKE_github_0001",
            CopilotAccountType.Individual,
            CopilotHeaders.FallbackEditorVersion,
            sp.GetRequiredService<IHttpClientFactory>(),
            timeProvider,
            showToken: false,
            TextWriter.Null,
            sp.GetRequiredService<ILogger<CopilotBearerSource>>());
        return (source, sp);
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, CancellationToken ct)
    {
        while (!await condition())
        {
            ct.ThrowIfCancellationRequested();
            await Task.Yield();
        }
    }

    private static async Task YieldAsync()
    {
        for (int i = 0; i < 5; i++)
        {
            await Task.Yield();
        }
    }

    private sealed class ThrowingContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            Task.FromException(new InvalidOperationException("simulated unexpected refresh failure"));

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
