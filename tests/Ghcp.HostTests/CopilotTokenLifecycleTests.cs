using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.UpstreamCredentials;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.HostTests;

public sealed class CopilotTokenLifecycleTests
{
    private static readonly Uri GitHubApiBase = new("https://github.api.test/");

    [Test, Timeout(10_000)]
    public async Task ScheduledRefreshRespectsSkewFloorAndReschedulesFromNewRefreshIn(CancellationToken ct)
    {
        var clock = new ObservingFakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        int exchanges = 0;
        var exchange2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exchange3 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        long exchange2Sequence = 0;

        var handler = new DelegateHttpHandler((req, _) =>
        {
            int n = Interlocked.Increment(ref exchanges);
            int refreshIn = n == 1 ? 1500 : 50;
            long exp = clock.GetUtcNow().AddSeconds(3600).ToUnixTimeSeconds();
            if (n == 2)
            {
                exchange2Sequence = clock.TimerSequence;
                exchange2.TrySetResult();
            }
            else if (n == 3)
            {
                exchange3.TrySetResult();
            }

            return Task.FromResult(JsonResponse(
                $"{{\"token\":\"mock-copilot-token-{n:D4}\",\"expires_at\":{exp},\"refresh_in\":{refreshIn},\"endpoints\":{{\"api\":\"https://copilot.api.test\"}}}}"));
        });

        (CopilotBearerSource source, ServiceProvider sp) = CreateSource(handler, clock);
        await using (sp)
        await using (source)
        {
            long initialSequence = clock.TimerSequence;
            await source.InitializeAsync(CancellationToken.None);
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(1440), initialSequence);
            await Assert.That(exchanges).IsEqualTo(1);
            await Assert.That((await source.GetBearerAsync(CancellationToken.None)).Token).IsEqualTo("mock-copilot-token-0001");

            clock.Advance(TimeSpan.FromSeconds(1439));
            await YieldAsync();
            await Assert.That(exchanges).IsEqualTo(1);

            clock.Advance(TimeSpan.FromSeconds(1));
            await exchange2.Task.WaitAsync(ct);
            await WaitUntilAsync(async () => (await source.GetBearerAsync(CancellationToken.None)).Token == "mock-copilot-token-0002", ct);
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(30), exchange2Sequence);

            clock.Advance(TimeSpan.FromSeconds(29));
            await YieldAsync();
            await Assert.That(exchanges).IsEqualTo(2);

            clock.Advance(TimeSpan.FromSeconds(1));
            await exchange3.Task.WaitAsync(ct);
            await WaitUntilAsync(async () => (await source.GetBearerAsync(CancellationToken.None)).Token == "mock-copilot-token-0003", ct);
        }
    }

    [Test, Timeout(10_000)]
    public async Task OutOfRangeExpiresAtAndRefreshInAreClampedWarnWithoutTokensAndKeepLoopAlive(CancellationToken ct)
    {
        var start = new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero);
        var clock = new ObservingFakeTimeProvider(start);
        var logProvider = new CapturingLoggerProvider();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(b =>
        {
            b.SetMinimumLevel(LogLevel.Trace);
            b.AddProvider(logProvider);
        });

        int exchanges = 0;
        var exchange2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exchange3 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        long exchange2Sequence = 0;

        var handler = new DelegateHttpHandler((_, _) =>
        {
            int n = Interlocked.Increment(ref exchanges);
            if (n == 1)
            {
                return Task.FromResult(JsonResponse(
                    """{"token":"mock-copilot-token-CLAMP-0001","expires_at":1000000000000000,"refresh_in":2147483647,"endpoints":{"api":"https://copilot.api.test"}}"""));
            }

            if (n == 2)
            {
                exchange2Sequence = clock.TimerSequence;
                exchange2.TrySetResult();
                return Task.FromResult(JsonResponse(
                    """{"token":"mock-copilot-token-CLAMP-0002","expires_at":-999,"refresh_in":0,"endpoints":{"api":"https://copilot.api.test"}}"""));
            }

            exchange3.TrySetResult();
            long exp3 = clock.GetUtcNow().AddSeconds(1800).ToUnixTimeSeconds();
            return Task.FromResult(JsonResponse(
                $"{{\"token\":\"mock-copilot-token-CLAMP-0003\",\"expires_at\":{exp3},\"refresh_in\":1500,\"endpoints\":{{\"api\":\"https://copilot.api.test\"}}}}"));
        });

        (CopilotBearerSource source, ServiceProvider sp) = CreateSource(handler, clock, loggerFactory: loggerFactory);
        await using (sp)
        await using (source)
        {
            long initialSequence = clock.TimerSequence;
            await source.InitializeAsync(ct);
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(86340), initialSequence);
            UpstreamBearer bearer1 = await source.GetBearerAsync(ct);
            await Assert.That(bearer1.Token).IsEqualTo("mock-copilot-token-CLAMP-0001");
            await Assert.That(bearer1.ExpiresAt).IsEqualTo(start + TimeSpan.FromHours(24));

            clock.Advance(TimeSpan.FromSeconds(86339));
            await YieldAsync();
            await Assert.That(Volatile.Read(ref exchanges)).IsEqualTo(1);

            clock.Advance(TimeSpan.FromSeconds(1));
            await exchange2.Task.WaitAsync(ct);
            await WaitUntilAsync(async () => (await source.GetBearerAsync(ct)).Token == "mock-copilot-token-CLAMP-0002", ct);
            UpstreamBearer bearer2 = await source.GetBearerAsync(ct);
            await Assert.That(bearer2.ExpiresAt).IsEqualTo(clock.GetUtcNow() + TimeSpan.FromSeconds(30));
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(30), exchange2Sequence);

            clock.Advance(TimeSpan.FromSeconds(29));
            await YieldAsync();
            await Assert.That(Volatile.Read(ref exchanges)).IsEqualTo(2);

            clock.Advance(TimeSpan.FromSeconds(1));
            await exchange3.Task.WaitAsync(ct);
            await WaitUntilAsync(async () => (await source.GetBearerAsync(ct)).Token == "mock-copilot-token-CLAMP-0003", ct);

            string allLogs = string.Join("\n", logProvider.Messages);
            await Assert.That(allLogs.Contains("clamped", StringComparison.OrdinalIgnoreCase)).IsTrue();
            await Assert.That(allLogs.Contains("mock-copilot-token-CLAMP-0001", StringComparison.Ordinal)).IsFalse();
            await Assert.That(allLogs.Contains("mock-copilot-token-CLAMP-0002", StringComparison.Ordinal)).IsFalse();
            await Assert.That(allLogs.Contains("mock-copilot-token-CLAMP-0003", StringComparison.Ordinal)).IsFalse();
        }
    }

    [Test, Timeout(10_000)]
    public async Task ScheduledRefreshFailureKeepsOldTokenAndRetriesAt45SecondsAnd503BackoffAnd401NotRetried(CancellationToken ct)
    {
        var clock = new ObservingFakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        var attemptTimes = new ConcurrentQueue<DateTimeOffset>();
        int exchanges = 0;

        TaskCompletionSource[] attemptSignals = Enumerable.Range(0, 9)
            .Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
            .ToArray();

        var handler = new DelegateHttpHandler((req, _) =>
        {
            int n = Interlocked.Increment(ref exchanges);
            attemptTimes.Enqueue(clock.GetUtcNow());
            if (n < attemptSignals.Length)
            {
                attemptSignals[n].TrySetResult();
            }

            if (n == 1)
            {
                long exp = clock.GetUtcNow().AddSeconds(3600).ToUnixTimeSeconds();
                return Task.FromResult(JsonResponse(
                    $"{{\"token\":\"mock-copilot-token-0001\",\"expires_at\":{exp},\"refresh_in\":120,\"endpoints\":{{\"api\":\"https://copilot.api.test\"}}}}"));
            }

            if (n <= 6)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }

            if (n == 7)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            }

            long exp2 = clock.GetUtcNow().AddSeconds(3600).ToUnixTimeSeconds();
            return Task.FromResult(JsonResponse(
                $"{{\"token\":\"mock-copilot-token-0002\",\"expires_at\":{exp2},\"refresh_in\":1500,\"endpoints\":{{\"api\":\"https://copilot.api.test\"}}}}"));
        });

        (CopilotBearerSource source, ServiceProvider sp) = CreateSource(handler, clock);
        await using (sp)
        await using (source)
        {
            long initialSequence = clock.TimerSequence;
            await source.InitializeAsync(CancellationToken.None);
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(60), initialSequence);
            await Assert.That(exchanges).IsEqualTo(1);

            long attempt2Sequence = clock.TimerSequence;
            clock.Advance(TimeSpan.FromSeconds(60));
            await attemptSignals[2].Task.WaitAsync(ct);
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(5), attempt2Sequence);

            int[] delays = [5, 10, 20, 40];
            for (int i = 0; i < delays.Length; i++)
            {
                clock.Advance(TimeSpan.FromSeconds(delays[i] - 1));
                await YieldAsync();
                await Assert.That(Volatile.Read(ref exchanges)).IsEqualTo(2 + i);

                long attemptSequence = clock.TimerSequence;
                clock.Advance(TimeSpan.FromSeconds(1));
                await attemptSignals[3 + i].Task.WaitAsync(ct);
                TimeSpan nextDelay = i + 1 < delays.Length
                    ? TimeSpan.FromSeconds(delays[i + 1])
                    : CopilotBearerSource.FailureRetryDelay;
                await clock.WaitForTimerAsync(nextDelay, attemptSequence);
            }

            await Assert.That((await source.GetBearerAsync(CancellationToken.None)).Token).IsEqualTo("mock-copilot-token-0001");

            clock.Advance(TimeSpan.FromSeconds(44));
            await YieldAsync();
            await Assert.That(Volatile.Read(ref exchanges)).IsEqualTo(6);

            long attempt7Sequence = clock.TimerSequence;
            clock.Advance(TimeSpan.FromSeconds(1));
            await attemptSignals[7].Task.WaitAsync(ct);
            await clock.WaitForTimerAsync(CopilotBearerSource.FailureRetryDelay, attempt7Sequence);

            clock.Advance(TimeSpan.FromSeconds(10));
            await YieldAsync();
            await Assert.That(Volatile.Read(ref exchanges)).IsEqualTo(7);

            clock.Advance(TimeSpan.FromSeconds(35));
            await attemptSignals[8].Task.WaitAsync(ct);
            await WaitUntilAsync(async () => (await source.GetBearerAsync(CancellationToken.None)).Token == "mock-copilot-token-0002", ct);
        }
    }

    [Test, Timeout(10_000)]
    public async Task ClockJumpPastExpiresAtRefreshesBeforeDispatch(CancellationToken ct)
    {
        var start = new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero);
        var clock = new FakeTimeProvider(start);
        int exchanges = 0;
        string? observedChatAuth = null;
        TimeSpan firstTokenLifetime = TimeSpan.FromSeconds(100);
        TimeSpan laterTokenLifetime = TimeSpan.FromSeconds(1800);
        const int refreshInSeconds = 1500;
        TimeSpan postExpiryJump = TimeSpan.FromSeconds(200);

        var handler = new DelegateHttpHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath == "/copilot_internal/v2/token")
            {
                int n = Interlocked.Increment(ref exchanges);
                long exp = n == 1
                    ? start.Add(firstTokenLifetime).ToUnixTimeSeconds()
                    : clock.GetUtcNow().Add(laterTokenLifetime).ToUnixTimeSeconds();
                return Task.FromResult(JsonResponse(
                    $"{{\"token\":\"mock-copilot-token-{n:D4}\",\"expires_at\":{exp},\"refresh_in\":{refreshInSeconds},\"endpoints\":{{\"api\":\"https://copilot.api.test\"}}}}"));
            }

            observedChatAuth = req.Headers.Authorization?.ToString();
            return Task.FromResult(JsonResponse("""{"id":"ok"}"""));
        });

        (CopilotBearerSource source, ServiceProvider sp) = CreateSource(handler, clock);
        await using (sp)
        await using (source)
        {
            await source.InitializeAsync(CancellationToken.None);
            await Assert.That(exchanges).IsEqualTo(1);

            clock.Advance(postExpiryJump);
            await YieldAsync();
            await Assert.That(exchanges).IsEqualTo(1);

            var dispatcher = new UpstreamDispatcher(sp.GetRequiredService<IHttpClientFactory>(), CopilotHeaders.FallbackEditorVersion, clock);
            await using UpstreamExchange exchange = await dispatcher.PostAsync(source, "chat/completions", "{}"u8.ToArray(), CancellationToken.None);

            await Assert.That((int)exchange.Response.StatusCode).IsEqualTo(200);
            await Assert.That(exchanges).IsEqualTo(2);
            await Assert.That(observedChatAuth).IsEqualTo("Bearer mock-copilot-token-0002");
        }
    }

    [Test, Timeout(10_000)]
    [Arguments("individual", "https://api.githubcopilot.com/", false)]
    [Arguments("business", "https://api.business.githubcopilot.com/", false)]
    [Arguments("enterprise", "https://api.enterprise.githubcopilot.com/", false)]
    [Arguments("bogus-tier", "https://api.githubcopilot.com/", true)]
    public async Task MissingEndpointsApiFallsBackByAccountTypeAndInvalidWarns(
        string rawAccountType,
        string expectedApiBase,
        bool expectWarning,
        CancellationToken ct)
    {
        var warnings = new List<string>();
        CopilotAccountType parsed = CopilotAccountTypeDefaults.ParseOrDefault(rawAccountType, warnings.Add);
        await Assert.That(warnings.Count > 0).IsEqualTo(expectWarning);

        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        var handler = new DelegateHttpHandler((_, _) =>
            Task.FromResult(JsonResponse("""{"token":"mock-copilot-token-0001","expires_at":1800000000,"refresh_in":1500}""")));

        var services = new ServiceCollection();
        CopilotHttpClientSetup.AddGitHubClient(services, () => handler);
        await using ServiceProvider sp = services.BuildServiceProvider();

        CopilotTokenLease lease = await CopilotTokenExchanger.ExchangeAsync(
            GitHubApiBase,
            "ghu_FAKE_0001",
            parsed,
            CopilotHeaders.FallbackEditorVersion,
            sp.GetRequiredService<IHttpClientFactory>(),
            clock,
            CancellationToken.None);

        await Assert.That(lease.Bearer.ApiBase.AbsoluteUri).IsEqualTo(expectedApiBase);
    }

    [Test, Timeout(10_000)]
    public async Task UnauthorizedTriggersOneRefreshAndOneReplayAndReplay401IsFinal(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        int exchanges = 0;
        int chatCalls = 0;
        bool rejectAllTokens = false;
        var receivedBodies = new ConcurrentQueue<string>();

        var handler = new DelegateHttpHandler(async (req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath == "/copilot_internal/v2/token")
            {
                int n = Interlocked.Increment(ref exchanges);
                long exp = clock.GetUtcNow().AddSeconds(1800).ToUnixTimeSeconds();
                return JsonResponse(
                    $"{{\"token\":\"mock-copilot-token-{n:D4}\",\"expires_at\":{exp},\"refresh_in\":1500,\"endpoints\":{{\"api\":\"https://copilot.api.test\"}}}}");
            }

            Interlocked.Increment(ref chatCalls);
            receivedBodies.Enqueue(await req.Content!.ReadAsStringAsync(ct));
            string auth = req.Headers.Authorization?.ToString() ?? string.Empty;
            if (rejectAllTokens || auth == "Bearer mock-copilot-token-0001")
            {
                string errorBody = rejectAllTokens && auth == "Bearer mock-copilot-token-0003"
                    ? """{"error":"replay-401"}"""
                    : """{"error":"initial-401"}""";
                return new HttpResponseMessage(HttpStatusCode.Unauthorized)
                {
                    Content = new StringContent(errorBody, Encoding.UTF8, "application/json"),
                };
            }

            return JsonResponse("""{"ok":true}""");
        });

        (CopilotBearerSource source, ServiceProvider sp) = CreateSource(handler, clock);
        await using (sp)
        await using (source)
        {
            await source.InitializeAsync(CancellationToken.None);
            var dispatcher = new UpstreamDispatcher(sp.GetRequiredService<IHttpClientFactory>(), CopilotHeaders.FallbackEditorVersion, clock);

            byte[] body = Encoding.UTF8.GetBytes("""{"model":"gpt-4o","messages":[]}""");
            await using UpstreamExchange ok = await dispatcher.PostAsync(source, "chat/completions", body, ct);
            await Assert.That((int)ok.Response.StatusCode).IsEqualTo(200);
            await Assert.That(exchanges).IsEqualTo(2);
            await Assert.That(chatCalls).IsEqualTo(2);
            await Assert.That(receivedBodies.Count).IsEqualTo(2);
            await Assert.That(receivedBodies.All(b => b == """{"model":"gpt-4o","messages":[]}""")).IsTrue();

            clock.Advance(TimeSpan.FromSeconds(6));
            rejectAllTokens = true;
            await AssertUnauthorizedAsync(dispatcher, source, body, """{"error":"replay-401"}""", ct);
            await Assert.That(exchanges).IsEqualTo(3);
            await Assert.That(chatCalls).IsEqualTo(4);
        }
    }

    [Test, Timeout(10_000)]
    public async Task OnDemandRefreshReusesResultWithinFiveSecondCooldownAndRefreshesAtFiveSeconds(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        int exchanges = 0;
        var observedChatTokens = new ConcurrentQueue<string>();
        const string token0001 = "Bearer mock-copilot-token-0001";
        const string token0002 = "Bearer mock-copilot-token-0002";
        TimeSpan withinCooldownAdvance = TimeSpan.FromSeconds(4);
        TimeSpan cooldownExpiryAdvance = TimeSpan.FromSeconds(1);

        var handler = new DelegateHttpHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath == "/copilot_internal/v2/token")
            {
                int n = Interlocked.Increment(ref exchanges);
                long exp = clock.GetUtcNow().AddSeconds(1800).ToUnixTimeSeconds();
                return Task.FromResult(JsonResponse(
                    $"{{\"token\":\"mock-copilot-token-{n:D4}\",\"expires_at\":{exp},\"refresh_in\":1500,\"endpoints\":{{\"api\":\"https://copilot.api.test\"}}}}"));
            }

            string auth = req.Headers.Authorization?.ToString() ?? string.Empty;
            observedChatTokens.Enqueue(auth);
            if (auth == token0001)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            }

            if (auth == token0002 && IsFirstAttemptOfCooldownProbe(observedChatTokens.Count))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            }

            return Task.FromResult(JsonResponse("""{"ok":true}"""));
        });

        (CopilotBearerSource source, ServiceProvider sp) = CreateSource(handler, clock);
        await using (sp)
        await using (source)
        {
            await source.InitializeAsync(ct);
            var dispatcher = new UpstreamDispatcher(sp.GetRequiredService<IHttpClientFactory>(), CopilotHeaders.FallbackEditorVersion, clock);

            await using UpstreamExchange r1 = await dispatcher.PostAsync(source, "chat/completions", "{}"u8.ToArray(), ct);
            await Assert.That((int)r1.Response.StatusCode).IsEqualTo(200);
            await Assert.That(exchanges).IsEqualTo(2);

            clock.Advance(withinCooldownAdvance);
            await using UpstreamExchange r2 = await dispatcher.PostAsync(source, "chat/completions", "{}"u8.ToArray(), ct);
            await Assert.That((int)r2.Response.StatusCode).IsEqualTo(200);
            await Assert.That(exchanges).IsEqualTo(2);

            clock.Advance(cooldownExpiryAdvance);
            await using UpstreamExchange r3 = await dispatcher.PostAsync(source, "chat/completions", "{}"u8.ToArray(), ct);
            await Assert.That((int)r3.Response.StatusCode).IsEqualTo(200);
            await Assert.That(exchanges).IsEqualTo(3);
            await Assert.That((await source.GetBearerAsync(ct)).Token).IsEqualTo("mock-copilot-token-0003");
        }
    }

    [Test, Timeout(10_000)]
    public async Task TenConcurrent401sShareOneRefreshAndReplayOnceEach(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        int exchanges = 0;
        int chatCalls = 0;
        var firstWaveGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allTenInRefresh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int firstWaveArrivals = 0;
        int refreshCallersEntered = 0;

        var handler = new DelegateHttpHandler(async (req, _) =>
        {
            if (req.RequestUri!.AbsolutePath == "/copilot_internal/v2/token")
            {
                int n = Interlocked.Increment(ref exchanges);
                if (n >= 2)
                {
                    await refreshGate.Task;
                }

                long exp = clock.GetUtcNow().AddSeconds(1800).ToUnixTimeSeconds();
                return JsonResponse(
                    $"{{\"token\":\"mock-copilot-token-{n:D4}\",\"expires_at\":{exp},\"refresh_in\":1500,\"endpoints\":{{\"api\":\"https://copilot.api.test\"}}}}");
            }

            Interlocked.Increment(ref chatCalls);
            string auth = req.Headers.Authorization?.ToString() ?? string.Empty;
            if (auth == "Bearer mock-copilot-token-0001")
            {
                if (Interlocked.Increment(ref firstWaveArrivals) == 10)
                {
                    firstWaveGate.TrySetResult();
                }

                await firstWaveGate.Task;
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }

            return JsonResponse("""{"ok":true}""");
        });

        (CopilotBearerSource source, ServiceProvider sp) = CreateSource(
            handler,
            clock,
            onRefreshCallerEntered: () =>
            {
                if (Interlocked.Increment(ref refreshCallersEntered) == 10)
                {
                    allTenInRefresh.TrySetResult();
                }
            });
        await using (sp)
        await using (source)
        {
            await source.InitializeAsync(CancellationToken.None);
            var dispatcher = new UpstreamDispatcher(sp.GetRequiredService<IHttpClientFactory>(), CopilotHeaders.FallbackEditorVersion, clock);
            byte[] body = "{}"u8.ToArray();

            Task<UpstreamExchange[]> allTasks = Task.WhenAll(
                Enumerable.Range(0, 10).Select(_ => dispatcher.PostAsync(source, "chat/completions", body, ct)));

            // Deterministically wait until all 10 callers have entered RefreshOnDemandCoreAsync while the single refresh is in flight.
            await allTenInRefresh.Task.WaitAsync(ct);
            refreshGate.TrySetResult();

            UpstreamExchange[] exchangesCompleted = await allTasks;

            foreach (UpstreamExchange exchange in exchangesCompleted)
            {
                await using (exchange)
                {
                    await Assert.That((int)exchange.Response.StatusCode).IsEqualTo(200);
                }
            }

            await Assert.That(exchanges).IsEqualTo(2);
            await Assert.That(chatCalls).IsEqualTo(20);
        }
    }

    [Test, Timeout(10_000)]
    public async Task FailedRefreshOn401ReturnsOriginal401Response(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        int exchanges = 0;
        int chatCalls = 0;

        var handler = new DelegateHttpHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath == "/copilot_internal/v2/token")
            {
                int n = Interlocked.Increment(ref exchanges);
                if (n == 1)
                {
                    long exp = clock.GetUtcNow().AddSeconds(1800).ToUnixTimeSeconds();
                    return Task.FromResult(JsonResponse(
                        $"{{\"token\":\"mock-copilot-token-0001\",\"expires_at\":{exp},\"refresh_in\":1500,\"endpoints\":{{\"api\":\"https://copilot.api.test\"}}}}"));
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            }

            Interlocked.Increment(ref chatCalls);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent("""{"original":"401-body"}""", Encoding.UTF8, "application/json"),
            });
        });

        (CopilotBearerSource source, ServiceProvider sp) = CreateSource(handler, clock);
        await using (sp)
        await using (source)
        {
            await source.InitializeAsync(CancellationToken.None);
            var dispatcher = new UpstreamDispatcher(sp.GetRequiredService<IHttpClientFactory>(), CopilotHeaders.FallbackEditorVersion, clock);

            await AssertUnauthorizedAsync(dispatcher, source, "{}"u8.ToArray(), """{"original":"401-body"}""", ct);
            await Assert.That(exchanges).IsEqualTo(2);
            await Assert.That(chatCalls).IsEqualTo(1);
        }
    }

    [Test, Timeout(10_000)]
    public async Task FailedOnDemandRefreshIsNotReusedAsSuccessAfterScheduledRefreshWithinCooldown(CancellationToken ct)
    {
        var clock = new ObservingFakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        int exchanges = 0;
        int chatCalls = 0;
        var scheduledSuccess = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        long exchange1Sequence = 0;

        var handler = new DelegateHttpHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath == "/copilot_internal/v2/token")
            {
                int n = Interlocked.Increment(ref exchanges);
                if (n == 1)
                {
                    exchange1Sequence = clock.TimerSequence;
                }

                if (n == 2)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
                }

                if (n == 3)
                {
                    scheduledSuccess.TrySetResult();
                }

                long exp = clock.GetUtcNow().AddSeconds(3600).ToUnixTimeSeconds();
                int refreshIn = n == 1 ? 40 : 1500;
                return Task.FromResult(JsonResponse(
                    $"{{\"token\":\"mock-copilot-token-{n:D4}\",\"expires_at\":{exp},\"refresh_in\":{refreshIn},\"endpoints\":{{\"api\":\"https://copilot.api.test\"}}}}"));
            }

            int call = Interlocked.Increment(ref chatCalls);
            if (call == 1)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
                {
                    Content = new StringContent("""{"original":"first-401"}""", Encoding.UTF8, "application/json"),
                });
            }

            if (call == 2)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
                {
                    Content = new StringContent("""{"original":"second-401"}""", Encoding.UTF8, "application/json"),
                });
            }

            return Task.FromResult(JsonResponse("""{"replayed":true}"""));
        });

        (CopilotBearerSource source, ServiceProvider sp) = CreateSource(handler, clock);
        await using (sp)
        await using (source)
        {
            await source.InitializeAsync(ct);
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(30), exchange1Sequence);

            var dispatcher = new UpstreamDispatcher(sp.GetRequiredService<IHttpClientFactory>(), CopilotHeaders.FallbackEditorVersion, clock);
            clock.Advance(TimeSpan.FromSeconds(26));

            await AssertUnauthorizedAsync(dispatcher, source, "{}"u8.ToArray(), """{"original":"first-401"}""", ct);
            await Assert.That(Volatile.Read(ref exchanges)).IsEqualTo(2);

            clock.Advance(TimeSpan.FromSeconds(4));
            await scheduledSuccess.Task.WaitAsync(ct);
            await WaitUntilAsync(async () => (await source.GetBearerAsync(ct)).Token == "mock-copilot-token-0003", ct);
            await Assert.That(Volatile.Read(ref exchanges)).IsEqualTo(3);

            await AssertUnauthorizedAsync(dispatcher, source, "{}"u8.ToArray(), """{"original":"second-401"}""", ct);
            await Assert.That(Volatile.Read(ref chatCalls)).IsEqualTo(2);
            await Assert.That(Volatile.Read(ref exchanges)).IsEqualTo(3);
        }
    }

    [Test, Timeout(10_000)]
    public async Task DispatcherDisposesOriginal401WhenRefreshThrows(CancellationToken ct)
    {
        var content = new DisposeTrackingContent();
        var handler = new DelegateHttpHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = content }));
        var services = new ServiceCollection();
        CopilotHttpClientSetup.AddCopilotClient(services, () => handler);
        await using ServiceProvider sp = services.BuildServiceProvider();
        var dispatcher = new UpstreamDispatcher(sp.GetRequiredService<IHttpClientFactory>(), CopilotHeaders.FallbackEditorVersion, new FakeTimeProvider());

        await Assert.That(() => dispatcher.PostAsync(
                new ThrowingRefreshBearerSource(),
                "chat/completions",
                "{}"u8.ToArray(),
                ct))
            .Throws<InvalidOperationException>();
        await Assert.That(content.IsDisposed).IsTrue();
    }

    private static async Task AssertUnauthorizedAsync(
        UpstreamDispatcher dispatcher,
        IUpstreamBearerSource source,
        byte[] body,
        string expectedMessage,
        CancellationToken cancellationToken)
    {
        try
        {
            await using UpstreamExchange exchange = await dispatcher.PostAsync(source, "chat/completions", body, cancellationToken);
            throw new InvalidOperationException($"Expected terminal 401, got {exchange.Response.StatusCode}.");
        }
        catch (UpstreamFailureException failure)
        {
            await Assert.That(failure.StatusCode).IsEqualTo(401);
            using JsonDocument payload = JsonDocument.Parse(failure.Body);
            await Assert.That(payload.RootElement.GetProperty("error").GetProperty("message").GetString()).IsEqualTo(expectedMessage);
        }
    }

    private static (CopilotBearerSource Source, ServiceProvider Provider) CreateSource(
        HttpMessageHandler handler,
        TimeProvider timeProvider,
        bool showToken = false,
        TextWriter? consoleOut = null,
        ILoggerFactory? loggerFactory = null,
        Action? onRefreshCallerEntered = null)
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
            showToken,
            consoleOut ?? TextWriter.Null,
            sp.GetRequiredService<ILogger<CopilotBearerSource>>(),
            onRefreshCallerEntered);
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

    private static bool IsFirstAttemptOfCooldownProbe(int callCount) => callCount is 3 or 5;

    private sealed class ThrowingRefreshBearerSource : IUpstreamBearerSource
    {
        public string? CurrentToken => "mock-copilot-token-0001";

        public ValueTask<UpstreamBearer> GetBearerAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(new UpstreamBearer(
                new Uri("https://copilot.api.test/"),
                "mock-copilot-token-0001",
                DateTimeOffset.UtcNow.AddHours(1)));

        public ValueTask<UpstreamBearer?> RefreshAfterUnauthorizedAsync(CancellationToken cancellationToken) =>
            ValueTask.FromException<UpstreamBearer?>(new InvalidOperationException("simulated refresh failure"));
    }

    private sealed class DisposeTrackingContent : HttpContent
    {
        public bool IsDisposed { get; private set; }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => Task.CompletedTask;

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }
}
