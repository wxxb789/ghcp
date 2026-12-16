using System.Collections.Concurrent;
using System.Net;
using System.Text;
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

        var handler = new DelegateHttpHandler((req, _) =>
        {
            int n = Interlocked.Increment(ref exchanges);
            int refreshIn = n == 1 ? 1500 : 50;
            long exp = clock.GetUtcNow().AddSeconds(3600).ToUnixTimeSeconds();
            if (n == 2)
            {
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

            // refresh_in 1500 -> delay 1440s: none at 1439s, one at 1440s
            clock.Advance(TimeSpan.FromSeconds(1439));
            await YieldAsync();
            await Assert.That(exchanges).IsEqualTo(1);

            long exchange2Sequence = clock.TimerSequence;
            clock.Advance(TimeSpan.FromSeconds(1));
            await exchange2.Task.WaitAsync(ct);
            await WaitUntilAsync(async () => (await source.GetBearerAsync(CancellationToken.None)).Token == "mock-copilot-token-0002", ct);
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(30), exchange2Sequence);

            // Second lease had refresh_in 50 -> clamped to floor 30s: none at 29s, one at 30s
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

        // Call 1: huge expires_at (1e15, would throw DateTimeOffset.FromUnixTimeSeconds) and refresh_in=int.MaxValue (would throw Task.Delay).
        //   Both clamp to ceiling (24h = 86400s); scheduled refresh fires at 86400 - 60 = 86340s.
        // Call 2: negative expires_at (-999) and refresh_in=0 (below floor).
        //   Both clamp to floor (+30s / 30s); scheduled refresh fires at 30s.
        // Call 3: normal token proving the loop is still alive.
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
            await Assert.That(bearer1.ExpiresAt).IsEqualTo(start + CopilotTokenExchanger.MaximumExpiresIn);

            // Ceiling refresh_in = 86400 -> delay = 86400 - 60 = 86340s
            clock.Advance(TimeSpan.FromSeconds(86339));
            await YieldAsync();
            await Assert.That(Volatile.Read(ref exchanges)).IsEqualTo(1);

            long exchange2Sequence = clock.TimerSequence;
            clock.Advance(TimeSpan.FromSeconds(1));
            await exchange2.Task.WaitAsync(ct);
            await WaitUntilAsync(async () => (await source.GetBearerAsync(ct)).Token == "mock-copilot-token-CLAMP-0002", ct);
            UpstreamBearer bearer2 = await source.GetBearerAsync(ct);
            await Assert.That(bearer2.ExpiresAt).IsEqualTo(clock.GetUtcNow() + CopilotTokenExchanger.MinimumExpiresIn);
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(30), exchange2Sequence);

            // Floor refresh_in = 30 -> delay = 30s -> call 3 proves the scheduled loop stayed alive.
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

        // Call 1: initial OK (refresh_in 120 -> delay 60s)
        // Call 2..6: 503 x 5 (1 initial + 4 retries at +5, +10, +20, +40s) -> fails, schedules retry at +45s
        // Call 7: 401 (non-transient -> NO retry, fails immediately, schedules retry at +45s)
        // Call 8: OK (mock-copilot-token-0002)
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

            // Trigger first scheduled refresh at +60s -> call 2 (503)
            long attempt2Sequence = clock.TimerSequence;
            clock.Advance(TimeSpan.FromSeconds(60));
            await attemptSignals[2].Task.WaitAsync(ct);
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(5), attempt2Sequence);

            // Backoff +5, +10, +20, +40 -> calls 3, 4, 5, 6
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

            // Old token is still active after the failed refresh.
            await Assert.That((await source.GetBearerAsync(CancellationToken.None)).Token).IsEqualTo("mock-copilot-token-0001");

            // Next scheduled attempt happens at +45s -> call 7 (401, not retried)
            clock.Advance(TimeSpan.FromSeconds(44));
            await YieldAsync();
            await Assert.That(Volatile.Read(ref exchanges)).IsEqualTo(6);

            long attempt7Sequence = clock.TimerSequence;
            clock.Advance(TimeSpan.FromSeconds(1));
            await attemptSignals[7].Task.WaitAsync(ct);
            await clock.WaitForTimerAsync(CopilotBearerSource.FailureRetryDelay, attempt7Sequence);

            // Advance 10s -> 401 was NOT retried at +5s
            clock.Advance(TimeSpan.FromSeconds(10));
            await YieldAsync();
            await Assert.That(Volatile.Read(ref exchanges)).IsEqualTo(7);

            // Remaining 35s to reach +45s -> call 8 succeeds!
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

        var handler = new DelegateHttpHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath == "/copilot_internal/v2/token")
            {
                int n = Interlocked.Increment(ref exchanges);
                // Token 1 has expires_at at +100s, but refresh_in=1500 so scheduled timer is at +1440s (not due at +200s!).
                long exp = n == 1
                    ? start.AddSeconds(100).ToUnixTimeSeconds()
                    : clock.GetUtcNow().AddSeconds(1800).ToUnixTimeSeconds();
                return Task.FromResult(JsonResponse(
                    $"{{\"token\":\"mock-copilot-token-{n:D4}\",\"expires_at\":{exp},\"refresh_in\":1500,\"endpoints\":{{\"api\":\"https://copilot.api.test\"}}}}"));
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

            // Jump clock past expires_at (+100s) without reaching scheduled timer (+1440s).
            clock.Advance(TimeSpan.FromSeconds(200));
            await YieldAsync();
            await Assert.That(exchanges).IsEqualTo(1);

            var dispatcher = new UpstreamDispatcher(sp.GetRequiredService<IHttpClientFactory>());
            using HttpResponseMessage response = await dispatcher.PostAsync(source, "chat/completions", "{}"u8.ToArray(), CancellationToken.None);

            await Assert.That((int)response.StatusCode).IsEqualTo(200);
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
                return new HttpResponseMessage(HttpStatusCode.Unauthorized)
                {
                    Content = new StringContent("""{"error":"revoked"}""", Encoding.UTF8, "application/json"),
                };
            }

            return JsonResponse("""{"ok":true}""");
        });

        (CopilotBearerSource source, ServiceProvider sp) = CreateSource(handler, clock);
        await using (sp)
        await using (source)
        {
            await source.InitializeAsync(CancellationToken.None);
            var dispatcher = new UpstreamDispatcher(sp.GetRequiredService<IHttpClientFactory>());

            byte[] body = Encoding.UTF8.GetBytes("""{"model":"gpt-4o","messages":[]}""");
            using HttpResponseMessage okResponse = await dispatcher.PostAsync(source, "chat/completions", body, CancellationToken.None);
            await Assert.That((int)okResponse.StatusCode).IsEqualTo(200);
            await Assert.That(exchanges).IsEqualTo(2);
            await Assert.That(chatCalls).IsEqualTo(2);
            await Assert.That(receivedBodies.Count).IsEqualTo(2);
            await Assert.That(receivedBodies.All(b => b == """{"model":"gpt-4o","messages":[]}""")).IsTrue();

            // Advance past 5s cooldown, make all tokens 401 -> replay's 401 is final, exchanges becomes 3 (not a loop).
            clock.Advance(TimeSpan.FromSeconds(6));
            rejectAllTokens = true;
            using HttpResponseMessage final401 = await dispatcher.PostAsync(source, "chat/completions", body, CancellationToken.None);
            await Assert.That((int)final401.StatusCode).IsEqualTo(401);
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
            // First request with token 0001 gets 401 -> refreshes to 0002 -> replay succeeds.
            // Second request at +4s gets 401 on first attempt -> cooldown reuses 0002 (no new exchange) -> replay succeeds on second attempt.
            // Third request at +5s gets 401 on token 0002 -> cooldown expired -> refreshes to 0003 -> replay succeeds.
            if (auth == "Bearer mock-copilot-token-0001")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            }

            if (auth == "Bearer mock-copilot-token-0002" && observedChatTokens.Count is 3 or 5)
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
            var dispatcher = new UpstreamDispatcher(sp.GetRequiredService<IHttpClientFactory>());

            // t=0: 401 triggers refresh -> exchanges becomes 2 (token 0002)
            using HttpResponseMessage r1 = await dispatcher.PostAsync(source, "chat/completions", "{}"u8.ToArray(), ct);
            await Assert.That((int)r1.StatusCode).IsEqualTo(200);
            await Assert.That(exchanges).IsEqualTo(2);

            // t=+4s: within 5s cooldown -> NO new exchange; replays with current token 0002
            clock.Advance(TimeSpan.FromSeconds(4));
            using HttpResponseMessage r2 = await dispatcher.PostAsync(source, "chat/completions", "{}"u8.ToArray(), ct);
            await Assert.That((int)r2.StatusCode).IsEqualTo(200);
            await Assert.That(exchanges).IsEqualTo(2);

            // t=+5s (1s more): cooldown elapsed -> new exchange -> exchanges becomes 3 (token 0003)
            clock.Advance(TimeSpan.FromSeconds(1));
            using HttpResponseMessage r3 = await dispatcher.PostAsync(source, "chat/completions", "{}"u8.ToArray(), ct);
            await Assert.That((int)r3.StatusCode).IsEqualTo(200);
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
            var dispatcher = new UpstreamDispatcher(sp.GetRequiredService<IHttpClientFactory>());
            byte[] body = "{}"u8.ToArray();

            Task<HttpResponseMessage[]> allTasks = Task.WhenAll(
                Enumerable.Range(0, 10).Select(_ => dispatcher.PostAsync(source, "chat/completions", body, CancellationToken.None)));

            // Deterministically wait until all 10 callers have entered RefreshOnDemandCoreAsync while the single refresh is in flight.
            await allTenInRefresh.Task.WaitAsync(ct);
            refreshGate.TrySetResult();

            HttpResponseMessage[] responses = await allTasks;

            foreach (HttpResponseMessage r in responses)
            {
                await Assert.That((int)r.StatusCode).IsEqualTo(200);
                r.Dispose();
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
            var dispatcher = new UpstreamDispatcher(sp.GetRequiredService<IHttpClientFactory>());

            using HttpResponseMessage response = await dispatcher.PostAsync(source, "chat/completions", "{}"u8.ToArray(), CancellationToken.None);
            string body = await response.Content.ReadAsStringAsync(ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(401);
            await Assert.That(body).IsEqualTo("""{"original":"401-body"}""");
            await Assert.That(exchanges).IsEqualTo(2);
            await Assert.That(chatCalls).IsEqualTo(1);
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
}
