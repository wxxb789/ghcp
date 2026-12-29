using System.Net;
using System.Text.Json;
using Ghcp.Features.AccountRegistry;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.DashboardOverview;
using Ghcp.Features.DashboardRefresh;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.UsageStatus;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DashboardMetadataRefreshTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 28, 0, 0, 0, TimeSpan.Zero);

    private static CopilotUsage Usage(string plan = "individual") => new(
        plan,
        "2026-02-01",
        new CopilotQuota(300, 297, 99, true, false),
        new CopilotQuota(0, 0, 100, false, false),
        new CopilotQuota(1000, 250, 25, false, true));

    private static ModelCatalog Catalog(bool loaded)
    {
        var catalog = new ModelCatalog(
            new UpstreamDispatcher(
                new CatalogHttpClientFactory(new CatalogHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK))),
                CopilotHeaders.FallbackEditorVersion,
                new FakeTimeProvider()),
            new CatalogBearerSource());
        if (loaded)
        {
            catalog.Publish([]);
        }

        return catalog;
    }

    private static AccountRuntime Runtime(string name, bool catalogLoaded = false, DateTimeOffset? validatedAt = null) =>
        new()
        {
            Name = name,
            TargetKind = AccountTargetKind.Github,
            Hostname = name + ".localhost",
            GitHubToken = "ghu_FAKE_" + name,
            GitHubApiBaseUrl = new Uri("https://github.api.test/"),
            GitHubValidatedAt = validatedAt,
            Bearer = new CatalogBearerSource(),
            Catalog = Catalog(catalogLoaded),
            Queue = null!,
            Dispatcher = null!,
        };

    private static AccountRuntimeAccessor Accessor(params AccountRuntime[] runtimes)
    {
        var table = new AccountRuntimeTable();
        AccountRuntime defaultRuntime = runtimes.Length > 0 ? runtimes[0] : Runtime("default");
        table.ConfigureLegacy(defaultRuntime);
        return new AccountRuntimeAccessor(table);
    }

    private static AccountRuntimeAccessor AccessorWithDefault(params AccountRuntime[] runtimes)
    {
        var table = new AccountRuntimeTable();
        table.ConfigureLegacy(Runtime("default"));
        return new AccountRuntimeAccessor(table);
    }

    private static AccountSnapshotEntry Entry(AccountRuntime runtime, bool isDefault = false) =>
        new(runtime.Name, runtime.Hostname ?? runtime.Name + ".localhost", isDefault, runtime);

    private static DashboardQuotaCache QuotaCache(FakeTimeProvider clock, bool fail = false)
    {
        return new DashboardQuotaCache(
            fail
                ? (_, _) => Task.FromException<CopilotUsage>(new InvalidOperationException("raw quota token secret"))
                : (_, _) => Task.FromResult(Usage()),
            clock);
    }

    private static DashboardMetadataRefresher Refresher(
        AccountRuntimeAccessor accessor,
        FakeTimeProvider clock,
        Func<CancellationToken, Task>? identity = null,
        Func<CancellationToken, Task>? models = null,
        TimeSpan? timeout = null) =>
        new(
            new DashboardMetadataRefreshDependencies(
                new DelegateIdentityRefresher(identity ?? (_ => Task.CompletedTask)),
                new DelegateModelRefresher(models ?? (_ => Task.CompletedTask))),
            accessor,
            clock,
            timeout);

    private static async Task<string> ExpectedStatusAsync(string caseName, CancellationToken ct)
    {
        using JsonDocument document = JsonDocument.Parse(
            await File.ReadAllBytesAsync(DashboardContractEvidence.FixturePath("DashboardRefresh/refresh-cases.json"), ct));
        foreach (JsonElement row in document.RootElement.GetProperty("statusMatrix").EnumerateArray())
        {
            if (string.Equals(row.GetProperty("name").GetString(), caseName, StringComparison.Ordinal))
            {
                return row.GetProperty("expected").GetString()!;
            }
        }

        throw new InvalidOperationException("missing status matrix row " + caseName);
    }

    private static DashboardMetadataRefreshAccount AccountRow(string name, string github, string models, string quota) =>
        new()
        {
            Name = name,
            Github = new DashboardMetadataStatus { Status = github },
            Models = new DashboardMetadataStatus { Status = models },
            Quota = new DashboardMetadataStatus { Status = quota },
        };

    [Test]
    public async Task SingleAccountAllSourcesOk(CancellationToken ct)
    {
        using JsonDocument fixture = JsonDocument.Parse(
            await File.ReadAllBytesAsync(DashboardContractEvidence.FixturePath("DashboardRefresh/refresh-cases.json"), ct));
        JsonElement timeout = fixture.RootElement.GetProperty("timeout");
        await Assert.That(DashboardMetadataRefresher.DefaultTimeout)
            .IsEqualTo(TimeSpan.FromMilliseconds(timeout.GetProperty("defaultMs").GetInt32()));
        await Assert.That(DashboardMetadataRefresher.TimeoutMessage)
            .IsEqualTo(timeout.GetProperty("message").GetString());
        string[] metadataStatuses = [.. fixture.RootElement.GetProperty("statuses").GetProperty("metadata")
            .EnumerateArray().Select(static item => item.GetString()!)];
        await Assert.That(metadataStatuses).Contains("ok");
        await Assert.That(metadataStatuses).Contains("not_applicable");

        var clock = new FakeTimeProvider(T0);
        AccountRuntime runtime = Runtime("default");
        AccountRuntimeAccessor accessor = Accessor(runtime);
        var refresher = Refresher(
            accessor,
            clock,
            identity: _ =>
            {
                runtime.GitHubLogin = "login";
                runtime.GitHubValidatedAt = clock.GetUtcNow();
                return Task.CompletedTask;
            },
            models: _ =>
            {
                runtime.Catalog.Publish([]);
                return Task.CompletedTask;
            });
        DashboardMetadataRefreshResult result = await refresher.Refresh(
            [Entry(runtime, isDefault: true)],
            QuotaCache(clock));
        await Assert.That(result.Status).IsEqualTo("ok");
        await Assert.That(result.Accounts.Count).IsEqualTo(1);
        await Assert.That(result.Accounts[0].Name).IsEqualTo("default");
        await Assert.That(result.Accounts[0].Github.Status).IsEqualTo("ok");
        await Assert.That(result.Accounts[0].Models.Status).IsEqualTo("ok");
        await Assert.That(result.Accounts[0].Quota.Status).IsEqualTo("ok");
    }

    [Test]
    public async Task GithubFailureWithPriorValidatedIsStale(CancellationToken ct)
    {
        string expected = await ExpectedStatusAsync("identityFailureWithPrior", ct);
        var clock = new FakeTimeProvider(T0);
        AccountRuntime runtime = Runtime("default", catalogLoaded: true, validatedAt: T0);
        AccountRuntimeAccessor accessor = Accessor(runtime);
        var refresher = Refresher(
            accessor,
            clock,
            identity: _ => Task.FromException(new InvalidOperationException("raw github token ghu_SECRET")),
            models: _ => Task.FromException(new InvalidOperationException("raw model error")));
        DashboardMetadataRefreshResult result = await refresher.Refresh([Entry(runtime)], QuotaCache(clock));
        await Assert.That(result.Accounts[0].Github.Status).IsEqualTo(expected);
        await Assert.That(result.Accounts[0].Models.Status).IsEqualTo("stale");
        await Assert.That(result.Status).IsEqualTo("partial");
        string serialized = JsonSerializer.Serialize(result, DashboardRefreshJsonContext.Default.DashboardMetadataRefreshResult);
        await Assert.That(serialized.Contains("ghu_SECRET", StringComparison.Ordinal)).IsFalse();
        await Assert.That(serialized.Contains("raw github", StringComparison.Ordinal)).IsFalse();
        await Assert.That(serialized.Contains("raw model", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task GithubFailureWithoutPriorIsUnavailable(CancellationToken ct)
    {
        string expected = await ExpectedStatusAsync("identityFailureWithoutPrior", ct);
        var clock = new FakeTimeProvider(T0);
        AccountRuntime runtime = Runtime("default", catalogLoaded: true);
        AccountRuntimeAccessor accessor = Accessor(runtime);
        var refresher = Refresher(
            accessor,
            clock,
            identity: _ => Task.FromException(new InvalidOperationException("identity failed")),
            models: _ => Task.CompletedTask);
        DashboardMetadataRefreshResult result = await refresher.Refresh([Entry(runtime)], QuotaCache(clock));
        await Assert.That(result.Accounts[0].Github.Status).IsEqualTo(expected);
        await Assert.That(result.Accounts[0].Models.Status).IsEqualTo("ok");
        await Assert.That(result.Accounts[0].Quota.Status).IsEqualTo("ok");
        await Assert.That(result.Status).IsEqualTo("partial");
    }

    [Test]
    public async Task ModelsFailureWithPriorCatalogIsStaleWithoutPriorUnavailable(CancellationToken ct)
    {
        string stale = await ExpectedStatusAsync("modelsFailureWithPrior", ct);
        string unavailable = await ExpectedStatusAsync("modelsFailureWithoutPrior", ct);
        var clock = new FakeTimeProvider(T0);
        AccountRuntime withPrior = Runtime("with-prior", catalogLoaded: true);
        var priorRefresher = Refresher(
            Accessor(withPrior),
            clock,
            identity: _ => Task.CompletedTask,
            models: _ => Task.FromException(new InvalidOperationException("models failed")));
        DashboardMetadataRefreshResult priorResult = await priorRefresher.Refresh(
            [Entry(withPrior)],
            QuotaCache(clock));
        await Assert.That(priorResult.Accounts[0].Models.Status).IsEqualTo(stale);
        await Assert.That(withPrior.Catalog.IsLoaded).IsTrue();

        AccountRuntime withoutPrior = Runtime("without-prior");
        var noPriorRefresher = Refresher(
            Accessor(withoutPrior),
            clock,
            identity: _ => Task.CompletedTask,
            models: _ => Task.FromException(new InvalidOperationException("models failed")));
        DashboardMetadataRefreshResult noPriorResult = await noPriorRefresher.Refresh(
            [Entry(withoutPrior)],
            QuotaCache(clock));
        await Assert.That(noPriorResult.Accounts[0].Models.Status).IsEqualTo(unavailable);
        await Assert.That(withoutPrior.Catalog.IsLoaded).IsFalse();
    }

    [Test]
    public async Task QuotaFailureIsUnavailable(CancellationToken ct)
    {
        string expected = await ExpectedStatusAsync("quotaFailure", ct);
        var clock = new FakeTimeProvider(T0);
        AccountRuntime runtime = Runtime("default");
        var refresher = Refresher(Accessor(runtime), clock);
        DashboardMetadataRefreshResult result = await refresher.Refresh(
            [Entry(runtime)],
            QuotaCache(clock, fail: true));
        await Assert.That(result.Accounts[0].Quota.Status).IsEqualTo(expected);
        await Assert.That(result.Accounts[0].Github.Status).IsEqualTo("ok");
        await Assert.That(result.Accounts[0].Models.Status).IsEqualTo("ok");
        await Assert.That(result.Status).IsEqualTo("partial");
        string serialized = JsonSerializer.Serialize(result, DashboardRefreshJsonContext.Default.DashboardMetadataRefreshResult);
        await Assert.That(serialized.Contains("raw quota", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task MetadataTimeoutReportsTheCachedQuotaInsteadOfUnavailable(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(T0);
        int loads = 0;
        var quota = new DashboardQuotaCache(
            (_, _) => Interlocked.Increment(ref loads) == 1
                ? Task.FromResult(Usage())
                : new TaskCompletionSource<CopilotUsage>(TaskCreationOptions.RunContinuationsAsynchronously).Task,
            clock);
        AccountRuntime runtime = Runtime("default");
        var refresher = Refresher(Accessor(runtime), clock, timeout: TimeSpan.FromSeconds(1));
        DashboardMetadataRefreshResult warm = await refresher.Refresh([Entry(runtime)], quota);
        await Assert.That(warm.Accounts[0].Quota.Status).IsEqualTo("ok");

        // The second refresh hangs on the quota load; the metadata deadline cancels only the wait, so
        // the last known quota stands instead of collapsing to a cold "unavailable".
        Task<DashboardMetadataRefreshResult> pending = refresher.Refresh([Entry(runtime)], quota);
        while (Volatile.Read(ref loads) < 2)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Yield();
        }

        clock.Advance(TimeSpan.FromSeconds(1));
        DashboardMetadataRefreshResult timedOut = await pending.WaitAsync(ct);
        await Assert.That(timedOut.Accounts[0].Quota.Status).IsEqualTo("ok");
        await Assert.That(timedOut.Accounts[0].Models.Status).IsEqualTo("ok");
    }

    [Test]
    public async Task MixedStatusesAggregatePartial(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(T0);
        AccountRuntime runtime = Runtime("default", catalogLoaded: true);
        var refresher = Refresher(
            Accessor(runtime),
            clock,
            identity: _ => Task.CompletedTask,
            models: _ => Task.FromException(new InvalidOperationException("models failed")));
        DashboardMetadataRefreshResult result = await refresher.Refresh(
            [Entry(runtime)],
            QuotaCache(clock, fail: true));
        await Assert.That(result.Accounts[0].Github.Status).IsEqualTo("ok");
        await Assert.That(result.Accounts[0].Models.Status).IsEqualTo("stale");
        await Assert.That(result.Accounts[0].Quota.Status).IsEqualTo("unavailable");
        await Assert.That(result.Status).IsEqualTo("partial");
    }

    [Test]
    public async Task NotApplicableOmittedFromAggregate(CancellationToken ct)
    {
        using JsonDocument fixture = JsonDocument.Parse(
            await File.ReadAllBytesAsync(DashboardContractEvidence.FixturePath("DashboardRefresh/refresh-cases.json"), ct));
        foreach (JsonElement item in fixture.RootElement.GetProperty("aggregateCases").EnumerateArray())
        {
            var accounts = new List<DashboardMetadataRefreshAccount>();
            int index = 0;
            foreach (JsonElement account in item.GetProperty("accounts").EnumerateArray())
            {
                accounts.Add(AccountRow(
                    "account-" + index++,
                    account.GetProperty("github").GetString()!,
                    account.GetProperty("models").GetString()!,
                    account.GetProperty("quota").GetString()!));
            }

            string actual = DashboardMetadataRefresher.AggregateStatus(accounts);
            await Assert.That(actual).IsEqualTo(item.GetProperty("expected").GetString())
                .Because(item.GetProperty("name").GetString() ?? string.Empty);
        }

        await Assert.That(DashboardMetadataRefresher.AggregateStatus(
            [AccountRow("not-applicable", "not_applicable", "not_applicable", "not_applicable")]))
            .IsEqualTo("ok");
    }

    [Test]
    public async Task TimeoutAbortsAndClearsInFlight(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(T0);
        AccountRuntime runtime = Runtime("default", catalogLoaded: true, validatedAt: T0);
        AccountRuntimeAccessor accessor = Accessor(runtime);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool hang = true;
        var refresher = Refresher(
            accessor,
            clock,
            identity: _ => Task.CompletedTask,
            models: async token =>
            {
                if (!hang)
                {
                    return;
                }

                started.TrySetResult();
                try
                {
                    await WaitForCancellationAsync(token);
                }
                catch (OperationCanceledException)
                {
                    cancelled.TrySetResult();
                    throw;
                }
            });

        Task<DashboardMetadataRefreshResult> pending = refresher.Refresh([Entry(runtime)], QuotaCache(clock));
        await started.Task.WaitAsync(ct);
        clock.Advance(TimeSpan.FromSeconds(5));
        DashboardMetadataRefreshResult timedOut = await pending.WaitAsync(ct);
        await cancelled.Task.WaitAsync(ct);
        await Assert.That(timedOut.Accounts[0].Models.Status).IsEqualTo("stale");
        await Assert.That(timedOut.Status).IsEqualTo("partial");

        hang = false;
        DashboardMetadataRefreshResult recovered = await refresher.Refresh([Entry(runtime)], QuotaCache(clock)).WaitAsync(ct);
        await Assert.That(recovered.Accounts[0].Models.Status).IsEqualTo("ok");
        await Assert.That(recovered.Status).IsEqualTo("ok");
    }

    [Test]
    public async Task NonCooperativeSourceTimesOutReleasesInFlightAndNextRefreshWorks(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(T0);
        AccountRuntime runtime = Runtime("default", catalogLoaded: true, validatedAt: T0);
        AccountRuntimeAccessor accessor = Accessor(runtime);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var refresher = Refresher(
            accessor,
            clock,
            identity: _ => Task.CompletedTask,
            models: async _ =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    started.TrySetResult();
                    await release.Task;
                    oldFinished.TrySetResult();
                }
            });

        Task<DashboardMetadataRefreshResult> pending = refresher.Refresh([Entry(runtime)], QuotaCache(clock));
        await started.Task.WaitAsync(ct);
        clock.Advance(TimeSpan.FromSeconds(5));
        DashboardMetadataRefreshResult timedOut = await pending.WaitAsync(ct);
        await Assert.That(timedOut.Accounts[0].Models.Status).IsEqualTo("stale");
        await Assert.That(timedOut.Status).IsEqualTo("partial");

        DashboardMetadataRefreshResult recovered = await refresher.Refresh([Entry(runtime)], QuotaCache(clock)).WaitAsync(ct);
        await Assert.That(recovered.Accounts[0].Models.Status).IsEqualTo("ok");
        await Assert.That(recovered.Status).IsEqualTo("ok");
        await Assert.That(Volatile.Read(ref calls)).IsEqualTo(2);

        release.TrySetResult();
        await oldFinished.Task.WaitAsync(ct);
    }

    [Test]
    public async Task SameFingerprintRuntimeCoalescesWhilePendingNewestReplacesQueuedAndDifferentRuntimeDoesNot(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(T0);
        AccountRuntime runtimeA = Runtime("a", catalogLoaded: true);
        AccountRuntime runtimeB = Runtime("b", catalogLoaded: true);
        AccountRuntime runtimeB2 = Runtime("b", catalogLoaded: true);
        AccountRuntimeAccessor accessor = Accessor(runtimeA);
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observed = new List<(string Name, AccountRuntime Runtime)>();
        int calls = 0;
        var refresher = Refresher(
            accessor,
            clock,
            models: async token =>
            {
                string name = accessor.Current.Name;
                lock (observed)
                {
                    observed.Add((name, accessor.Current));
                }

                if (string.Equals(name, "a", StringComparison.Ordinal) && Interlocked.Increment(ref calls) == 1)
                {
                    firstStarted.TrySetResult();
                    await releaseFirst.Task.WaitAsync(token);
                }
            });

        Task<DashboardMetadataRefreshResult> first = refresher.Refresh([Entry(runtimeA, true)], QuotaCache(clock));
        await firstStarted.Task.WaitAsync(ct);
        Task<DashboardMetadataRefreshResult> same = refresher.Refresh([Entry(runtimeA, true)], QuotaCache(clock));
        await Assert.That(ReferenceEquals(first, same)).IsTrue();

        Task<DashboardMetadataRefreshResult> queued = refresher.Refresh(
            [Entry(runtimeA, true), Entry(runtimeB)],
            QuotaCache(clock));
        Task<DashboardMetadataRefreshResult> newest = refresher.Refresh(
            [Entry(runtimeA, true), Entry(runtimeB2)],
            QuotaCache(clock));
        await Assert.That(ReferenceEquals(queued, newest)).IsTrue();

        releaseFirst.TrySetResult();
        await Task.WhenAll(first, queued, newest).WaitAsync(ct);
        await Assert.That(observed.Count(static item => item.Name == "a")).IsEqualTo(2);
        await Assert.That(observed.Count(static item => item.Name == "b")).IsEqualTo(1);
        await Assert.That(observed.Any(item => ReferenceEquals(item.Runtime, runtimeB2))).IsTrue();
        await Assert.That(observed.Any(item => ReferenceEquals(item.Runtime, runtimeB))).IsFalse();

        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observedRuntimes = new List<AccountRuntime>();
        var secondRefresher = Refresher(
            accessor,
            clock,
            models: async token =>
            {
                observedRuntimes.Add(accessor.Current);
                if (observedRuntimes.Count == 1)
                {
                    secondStarted.TrySetResult();
                    await releaseSecond.Task.WaitAsync(token);
                }
            });
        AccountRuntime replacement = Runtime("a", catalogLoaded: true);
        Task<DashboardMetadataRefreshResult> firstRuntime = secondRefresher.Refresh([Entry(runtimeA, true)], QuotaCache(clock));
        await secondStarted.Task.WaitAsync(ct);
        Task<DashboardMetadataRefreshResult> otherRuntime = secondRefresher.Refresh([Entry(replacement, true)], QuotaCache(clock));
        await Assert.That(ReferenceEquals(firstRuntime, otherRuntime)).IsFalse();
        releaseSecond.TrySetResult();
        await Task.WhenAll(firstRuntime, otherRuntime).WaitAsync(ct);
        await Assert.That(observedRuntimes.Count).IsEqualTo(2);
        await Assert.That(ReferenceEquals(observedRuntimes[0], runtimeA)).IsTrue();
        await Assert.That(ReferenceEquals(observedRuntimes[1], replacement)).IsTrue();
    }

    [Test]
    public async Task PerAccountRefreshBindsRuntime(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(T0);
        AccountRuntime runtimeA = Runtime("a");
        AccountRuntime runtimeB = Runtime("b");
        AccountRuntimeAccessor accessor = AccessorWithDefault(runtimeA, runtimeB);
        var identitySeen = new List<(string Name, AccountRuntime Runtime)>();
        var modelSeen = new List<(string Name, AccountRuntime Runtime)>();
        var quotaSeen = new List<(string Name, AccountRuntime Runtime)>();
        var refresher = Refresher(
            accessor,
            clock,
            identity: async _ =>
            {
                AccountRuntime before = accessor.Current;
                await Task.Yield();
                AccountRuntime after = accessor.Current;
                lock (identitySeen)
                {
                    identitySeen.Add((before.Name, before));
                    if (!ReferenceEquals(before, after))
                    {
                        throw new InvalidOperationException("runtime binding leaked across await");
                    }
                }
            },
            models: async _ =>
            {
                AccountRuntime before = accessor.Current;
                await Task.Yield();
                AccountRuntime after = accessor.Current;
                lock (modelSeen)
                {
                    modelSeen.Add((before.Name, before));
                    if (!ReferenceEquals(before, after))
                    {
                        throw new InvalidOperationException("runtime binding leaked across await");
                    }
                }
            });
        var cache = new DashboardQuotaCache(
            async (runtime, token) =>
            {
                AccountRuntime before = accessor.Current;
                await Task.Yield();
                AccountRuntime after = accessor.Current;
                lock (quotaSeen)
                {
                    quotaSeen.Add((before.Name, before));
                    if (!ReferenceEquals(before, after))
                    {
                        throw new InvalidOperationException("runtime binding leaked across await");
                    }
                }

                token.ThrowIfCancellationRequested();
                return Usage();
            },
            clock);
        DashboardMetadataRefreshResult result = await refresher.Refresh(
            [Entry(runtimeA, true), Entry(runtimeB)],
            cache);
        await Assert.That(result.Accounts.Select(static account => account.Name).SequenceEqual(["a", "b"])).IsTrue();
        await Assert.That(result.Status).IsEqualTo("ok");
        foreach ((string name, AccountRuntime runtime) in identitySeen)
        {
            AccountRuntime expected = name == "a" ? runtimeA : runtimeB;
            await Assert.That(ReferenceEquals(runtime, expected)).IsTrue().Because(name);
        }

        foreach ((string name, AccountRuntime runtime) in modelSeen)
        {
            AccountRuntime expected = name == "a" ? runtimeA : runtimeB;
            await Assert.That(ReferenceEquals(runtime, expected)).IsTrue().Because(name);
        }

        foreach ((string name, AccountRuntime runtime) in quotaSeen)
        {
            AccountRuntime expected = name == "a" ? runtimeA : runtimeB;
            await Assert.That(ReferenceEquals(runtime, expected)).IsTrue().Because(name);
        }

        await Assert.That(identitySeen.Select(static item => item.Name).OrderBy(static name => name).SequenceEqual(["a", "b"])).IsTrue();
        await Assert.That(modelSeen.Select(static item => item.Name).OrderBy(static name => name).SequenceEqual(["a", "b"])).IsTrue();
        await Assert.That(quotaSeen.Select(static item => item.Name).OrderBy(static name => name).SequenceEqual(["a", "b"])).IsTrue();
    }

    private sealed class DelegateIdentityRefresher(Func<CancellationToken, Task> action) : IAccountIdentityRefresher
    {
        public Task RefreshAsync(CancellationToken cancellationToken) => action(cancellationToken);
    }

    private sealed class DelegateModelRefresher(Func<CancellationToken, Task> action) : IAccountModelRefresher
    {
        public Task RefreshAsync(CancellationToken cancellationToken) => action(cancellationToken);
    }

    private static async Task WaitForCancellationAsync(CancellationToken token)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenRegistration registration = token.Register(() => completion.TrySetCanceled(token));
        await completion.Task;
    }
}
