using System.Text.Json;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.DashboardOverview;
using Ghcp.Features.UsageStatus;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DashboardQuotaCacheTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 27, 0, 0, 0, TimeSpan.Zero);

    private static AccountRuntime Runtime(string name) => new()
    {
        Name = name,
        TargetKind = AccountTargetKind.Github,
        GitHubToken = "ghu_FAKE_" + name,
        GitHubApiBaseUrl = new Uri("https://github.api.test/"),
        Bearer = null!,
        Catalog = null!,
        Queue = null!,
        Dispatcher = null!,
    };

    private static CopilotUsage Usage(string plan = "individual") => new(
        plan,
        "2026-02-01",
        new CopilotQuota(300, 297, 99, true, false),
        new CopilotQuota(0, 0, 100, false, false),
        new CopilotQuota(1000, 250, 25, false, true));

    [Test]
    public async Task QuotaProjectionFieldsMatchFixture(CancellationToken ct)
    {
        using JsonDocument fixture = await ObservabilityEvidence.FixtureJsonAsync(
            ObservabilityEvidence.OverviewFixtures + "/quota-cases.json", CancellationToken.None);
        JsonElement first = fixture.RootElement.GetProperty("cases")[0];
        byte[] usageBytes = System.Text.Encoding.UTF8.GetBytes(first.GetProperty("usageJson").GetString()!);
        await Assert.That(CopilotUsage.TryParse(usageBytes, out CopilotUsage? usage)).IsTrue();
        DateTimeOffset fetchedAt = DateTimeOffset.Parse(
            first.GetProperty("fetchedAt").GetString()!,
            System.Globalization.CultureInfo.InvariantCulture);
        DashboardQuota projection = DashboardQuotaProjection.FromUsage(usage!, fetchedAt);
        using JsonDocument expected = JsonDocument.Parse(first.GetProperty("expected").GetRawText());
        using JsonDocument actual = JsonDocument.Parse(
            JsonSerializer.Serialize(projection, DashboardOverviewJsonContext.Default.DashboardQuota));
        await Assert.That(JsonElement.DeepEquals(actual.RootElement, expected.RootElement)).IsTrue();
    }

    [Test]
    public async Task TtlCacheHitAvoidsSecondLoad(CancellationToken ct)
    {
        var time = new FakeTimeProvider(T0);
        int loads = 0;
        var cache = new DashboardQuotaCache((_, _) => { Interlocked.Increment(ref loads); return Task.FromResult(Usage()); }, time);
        AccountRuntime runtime = Runtime("a");
        DashboardQuota first = await cache.GetAsync(runtime, ct);
        time.Advance(TimeSpan.FromSeconds(59));
        DashboardQuota second = await cache.GetAsync(runtime, ct);
        await Assert.That(loads).IsEqualTo(1);
        await Assert.That(second).IsEqualTo(first);
        await Assert.That(first.Status).IsEqualTo("ok");
    }

    [Test]
    public async Task ForceRefreshBypassesCachedEntry(CancellationToken ct)
    {
        var time = new FakeTimeProvider(T0);
        int loads = 0;
        var cache = new DashboardQuotaCache((_, _) => { int value = Interlocked.Increment(ref loads); return Task.FromResult(Usage("plan-" + value)); }, time);
        AccountRuntime runtime = Runtime("a");
        await cache.GetAsync(runtime, ct);
        DashboardQuota refreshed = await cache.RefreshAsync(runtime, ct);
        await Assert.That(loads).IsEqualTo(2);
        await Assert.That(refreshed.Plan).IsEqualTo("plan-2");
    }

    [Test]
    public async Task ConcurrentGetsCoalesceIntoOneLoad(CancellationToken ct)
    {
        var time = new FakeTimeProvider(T0);
        int loads = 0;
        var completion = new TaskCompletionSource<CopilotUsage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cache = new DashboardQuotaCache((_, _) => { Interlocked.Increment(ref loads); return completion.Task; }, time);
        AccountRuntime runtime = Runtime("a");
        Task<DashboardQuota> first = cache.GetAsync(runtime, ct);
        Task<DashboardQuota> second = cache.GetAsync(runtime, ct);
        completion.SetResult(Usage());
        DashboardQuota[] results = await Task.WhenAll(first, second);
        await Assert.That(loads).IsEqualTo(1);
        await Assert.That(results[0]).IsEqualTo(results[1]);
    }

    [Test]
    public async Task DistinctRuntimesHaveIsolatedCaches(CancellationToken ct)
    {
        var time = new FakeTimeProvider(T0);
        int loads = 0;
        var cache = new DashboardQuotaCache((runtime, _) =>
        {
            Interlocked.Increment(ref loads);
            return Task.FromResult(Usage(runtime.Name));
        }, time);
        DashboardQuota first = await cache.GetAsync(Runtime("a"), ct);
        DashboardQuota second = await cache.GetAsync(Runtime("b"), ct);
        await Assert.That(loads).IsEqualTo(2);
        await Assert.That(first.Plan).IsEqualTo("a");
        await Assert.That(second.Plan).IsEqualTo("b");
    }

    [Test]
    public async Task SameNameReplacementHasSeparateCache(CancellationToken ct)
    {
        var time = new FakeTimeProvider(T0);
        int loads = 0;
        var cache = new DashboardQuotaCache((_, _) => { Interlocked.Increment(ref loads); return Task.FromResult(Usage()); }, time);
        const string name = "same-name";
        await cache.GetAsync(Runtime(name), ct);
        await cache.GetAsync(Runtime(name), ct);
        await Assert.That(loads).IsEqualTo(2);
    }

    [Test]
    public async Task UnavailableFailureIsCachedForTheTtl(CancellationToken ct)
    {
        var time = new FakeTimeProvider(T0);
        int loads = 0;
        var cache = new DashboardQuotaCache((_, _) => { Interlocked.Increment(ref loads); return Task.FromException<CopilotUsage>(new InvalidOperationException("boom")); }, time);
        AccountRuntime runtime = Runtime("a");
        DashboardQuota first = await cache.GetAsync(runtime, ct);
        time.Advance(TimeSpan.FromSeconds(30));
        DashboardQuota second = await cache.GetAsync(runtime, ct);
        await Assert.That(loads).IsEqualTo(1);
        await Assert.That(first.Status).IsEqualTo("unavailable");
        await Assert.That(second.Status).IsEqualTo("unavailable");
        await Assert.That(second.Chat).IsNull();
    }

    [Test]
    public async Task FailureAfterPriorValueReturnsStaleWithPriorFields(CancellationToken ct)
    {
        var time = new FakeTimeProvider(T0);
        int loads = 0;
        var cache = new DashboardQuotaCache((_, _) =>
        {
            int attempt = Interlocked.Increment(ref loads);
            return attempt == 1
                ? Task.FromResult(Usage("individual"))
                : Task.FromException<CopilotUsage>(new InvalidOperationException("boom"));
        }, time);
        AccountRuntime runtime = Runtime("a");
        DashboardQuota first = await cache.GetAsync(runtime, ct);
        time.Advance(TimeSpan.FromSeconds(61));
        DashboardQuota stale = await cache.GetAsync(runtime, ct);
        await Assert.That(first.Status).IsEqualTo("ok");
        await Assert.That(stale.Status).IsEqualTo("stale");
        await Assert.That(stale.Plan).IsEqualTo("individual");
        await Assert.That(stale.FetchedAt).IsEqualTo(first.FetchedAt);
        await Assert.That(stale.Chat).IsEqualTo(first.Chat);
    }

    [Test]
    public async Task TimeoutAfterPriorValueReturnsStale(CancellationToken ct)
    {
        var time = new FakeTimeProvider(T0);
        int loads = 0;
        var cache = new DashboardQuotaCache((_, cancellationToken) =>
        {
            int attempt = Interlocked.Increment(ref loads);
            if (attempt == 1)
            {
                return Task.FromResult(Usage("individual"));
            }

            var never = new TaskCompletionSource<CopilotUsage>(TaskCreationOptions.RunContinuationsAsynchronously);
            cancellationToken.Register(() => never.TrySetCanceled(cancellationToken));
            return never.Task;
        }, time);
        AccountRuntime runtime = Runtime("a");
        DashboardQuota first = await cache.GetAsync(runtime, ct);
        time.Advance(TimeSpan.FromSeconds(61));
        Task<DashboardQuota> pending = cache.GetAsync(runtime, ct);
        time.Advance(TimeSpan.FromSeconds(5));
        DashboardQuota stale = await pending;
        await Assert.That(first.Status).IsEqualTo("ok");
        await Assert.That(stale.Status).IsEqualTo("stale");
        await Assert.That(stale.Plan).IsEqualTo("individual");
        await Assert.That(loads).IsEqualTo(2);
    }

    [Test]
    public async Task ResetClearsCachedAndInFlightState(CancellationToken ct)
    {
        var time = new FakeTimeProvider(T0);
        int loads = 0;
        var cache = new DashboardQuotaCache((_, _) => { Interlocked.Increment(ref loads); return Task.FromResult(Usage()); }, time);
        AccountRuntime runtime = Runtime("a");
        await cache.GetAsync(runtime, ct);
        cache.Reset();
        await cache.GetAsync(runtime, ct);
        await Assert.That(loads).IsEqualTo(2);
    }
}
