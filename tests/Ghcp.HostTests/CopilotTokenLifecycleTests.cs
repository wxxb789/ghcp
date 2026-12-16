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
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        int exchanges = 0;

        var handler = new DelegateHttpHandler((req, _) =>
        {
            int n = Interlocked.Increment(ref exchanges);
            int refreshIn = n == 1 ? 1500 : 50;
            long exp = clock.GetUtcNow().AddSeconds(3600).ToUnixTimeSeconds();
            return Task.FromResult(JsonResponse(
                $"{{\"token\":\"mock-copilot-token-{n:D4}\",\"expires_at\":{exp},\"refresh_in\":{refreshIn},\"endpoints\":{{\"api\":\"https://copilot.api.test\"}}}}"));
        });

        (CopilotBearerSource source, ServiceProvider sp) = CreateSource(handler, clock);
        await using (sp)
        await using (source)
        {
            await source.InitializeAsync(CancellationToken.None);
            await Assert.That(exchanges).IsEqualTo(1);
            await Assert.That((await source.GetBearerAsync(CancellationToken.None)).Token).IsEqualTo("mock-copilot-token-0001");

            // refresh_in 1500 -> delay 1440s: none at 1439s, one at 1440s
            clock.Advance(TimeSpan.FromSeconds(1439));
            await YieldAsync();
            await Assert.That(exchanges).IsEqualTo(1);

            clock.Advance(TimeSpan.FromSeconds(1));
            await WaitForCountAsync(() => Volatile.Read(ref exchanges), 2);
            await Assert.That((await source.GetBearerAsync(CancellationToken.None)).Token).IsEqualTo("mock-copilot-token-0002");

            // Second lease had refresh_in 50 -> clamped to floor 30s: none at 29s, one at 30s
            clock.Advance(TimeSpan.FromSeconds(29));
            await YieldAsync();
            await Assert.That(exchanges).IsEqualTo(2);

            clock.Advance(TimeSpan.FromSeconds(1));
            await WaitForCountAsync(() => Volatile.Read(ref exchanges), 3);
            await Assert.That((await source.GetBearerAsync(CancellationToken.None)).Token).IsEqualTo("mock-copilot-token-0003");
        }
    }

    [Test, Timeout(10_000)]
    public async Task ScheduledRefreshFailureKeepsOldTokenAndRetriesAt45SecondsAnd503BackoffAnd401NotRetried(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        var attemptTimes = new ConcurrentQueue<DateTimeOffset>();
        int exchanges = 0;

        // Call 1: initial OK (refresh_in 120 -> delay 60s)
        // Call 2..6: 503 x 5 (1 initial + 4 retries at +5, +10, +20, +40s) -> fails, schedules retry at +45s
        // Call 7: 401 (non-transient -> NO retry, fails immediately, schedules retry at +45s)
        // Call 8: OK (mock-copilot-token-0002)
        var handler = new DelegateHttpHandler((req, _) =>
        {
            int n = Interlocked.Increment(ref exchanges);
            attemptTimes.Enqueue(clock.GetUtcNow());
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
            await source.InitializeAsync(CancellationToken.None);
            await Assert.That(exchanges).IsEqualTo(1);

            // Trigger first scheduled refresh at +60s -> call 2 (503)
            clock.Advance(TimeSpan.FromSeconds(60));
            await WaitForCountAsync(() => Volatile.Read(ref exchanges), 2);

            // Backoff +5, +10, +20, +40 -> calls 3, 4, 5, 6
            int[] delays = [5, 10, 20, 40];
            for (int i = 0; i < delays.Length; i++)
            {
                clock.Advance(TimeSpan.FromSeconds(delays[i] - 1));
                await YieldAsync();
                await Assert.That(Volatile.Read(ref exchanges)).IsEqualTo(2 + i);

                clock.Advance(TimeSpan.FromSeconds(1));
                await WaitForCountAsync(() => Volatile.Read(ref exchanges), 3 + i);
            }

            // Old token is still active after the failed refresh.
            await Assert.That((await source.GetBearerAsync(CancellationToken.None)).Token).IsEqualTo("mock-copilot-token-0001");

            // Next scheduled attempt happens at +45s -> call 7 (401, not retried)
            clock.Advance(TimeSpan.FromSeconds(44));
            await YieldAsync();
            await Assert.That(Volatile.Read(ref exchanges)).IsEqualTo(6);

            clock.Advance(TimeSpan.FromSeconds(1));
            await WaitForCountAsync(() => Volatile.Read(ref exchanges), 7);

            // Advance 10s -> 401 was NOT retried at +5s
            clock.Advance(TimeSpan.FromSeconds(10));
            await YieldAsync();
            await Assert.That(Volatile.Read(ref exchanges)).IsEqualTo(7);

            // Remaining 35s to reach +45s -> call 8 succeeds!
            clock.Advance(TimeSpan.FromSeconds(35));
            await WaitForCountAsync(() => Volatile.Read(ref exchanges), 8);
            await Assert.That((await source.GetBearerAsync(CancellationToken.None)).Token).IsEqualTo("mock-copilot-token-0002");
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
    public async Task TenConcurrent401sShareOneRefreshAndReplayOnceEach(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        int exchanges = 0;
        int chatCalls = 0;
        var firstWaveGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int firstWaveArrivals = 0;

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

        (CopilotBearerSource source, ServiceProvider sp) = CreateSource(handler, clock);
        await using (sp)
        await using (source)
        {
            await source.InitializeAsync(CancellationToken.None);
            var dispatcher = new UpstreamDispatcher(sp.GetRequiredService<IHttpClientFactory>());
            byte[] body = "{}"u8.ToArray();

            Task<HttpResponseMessage[]> allTasks = Task.WhenAll(
                Enumerable.Range(0, 10).Select(_ => dispatcher.PostAsync(source, "chat/completions", body, CancellationToken.None)));

            // Wait until the first refresh has started and all 10 callers have hit 401 and entered refresh.
            await WaitForCountAsync(() => Volatile.Read(ref exchanges), 2);
            await Task.Delay(25, ct);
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
            sp.GetRequiredService<IHttpClientFactory>(),
            timeProvider,
            showToken,
            consoleOut ?? TextWriter.Null,
            sp.GetRequiredService<ILogger<CopilotBearerSource>>());
        return (source, sp);
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static async Task WaitForCountAsync(Func<int> getter, int expected)
    {
        for (int i = 0; i < 200 && getter() < expected; i++)
        {
            await Task.Delay(5);
        }

        await Assert.That(getter()).IsGreaterThanOrEqualTo(expected);
    }

    private static async Task YieldAsync()
    {
        for (int i = 0; i < 5; i++)
        {
            await Task.Yield();
        }
    }
}
