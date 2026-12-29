using System.Runtime.CompilerServices;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.UsageStatus;

namespace Ghcp.Features.DashboardOverview;

/// <summary>
/// Per-runtime quota cache/in-flight table: TTL 60s, timeout 5s, force refresh, coalescing,
/// cached failure, stale-with-prior-value failure and reset, keyed by runtime identity.
/// </summary>
public sealed class DashboardQuotaCache
{
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

    private readonly Func<AccountRuntime, CancellationToken, Task<CopilotUsage>> _loader;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _ttl;
    private readonly TimeSpan _timeout;
    private readonly Lock _gate = new();
    private ConditionalWeakTable<object, QuotaCacheSlot> _slots = new();

    public DashboardQuotaCache(
        Func<AccountRuntime, CancellationToken, Task<CopilotUsage>> loader,
        TimeProvider? timeProvider = null,
        TimeSpan? ttl = null,
        TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(loader);
        _loader = loader;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _ttl = ttl ?? DefaultTtl;
        _timeout = timeout ?? DefaultTimeout;
    }

    public Task<DashboardQuota> GetAsync(AccountRuntime runtime, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        return LoadAsync(runtime, force: false, cancellationToken);
    }

    /// <summary>
    /// Force-refresh entry point: called by Goal 0016c's refresh route (and cache tests) to bypass
    /// the TTL while retaining coalescing and stale-on-failure behavior.
    /// </summary>
    public Task<DashboardQuota> RefreshAsync(AccountRuntime runtime, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        return LoadAsync(runtime, force: true, cancellationToken);
    }

    public void Reset()
    {
        lock (_gate)
        {
            _slots = new ConditionalWeakTable<object, QuotaCacheSlot>();
        }
    }

    /// <summary>
    /// The last cached quota for a runtime without starting or joining a load: a caller whose own
    /// deadline cancelled its wait reports the last known value instead of a cold failure.
    /// </summary>
    public DashboardQuota? Cached(AccountRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        QuotaCacheSlot slot = GetSlot(runtime);
        lock (slot.Gate)
        {
            return slot.Cached?.Value;
        }
    }

    private async Task<DashboardQuota> LoadAsync(AccountRuntime runtime, bool force, CancellationToken cancellationToken)
    {
        QuotaCacheSlot slot = GetSlot(runtime);
        Task<DashboardQuota> inFlight;
        lock (slot.Gate)
        {
            if (!force && slot.Cached is { } cached && _timeProvider.GetUtcNow() < cached.ExpiresAt)
            {
                return cached.Value;
            }

            if (slot.InFlight is { } current)
            {
                inFlight = current;
            }
            else
            {
                var completion = new TaskCompletionSource<DashboardQuota>(TaskCreationOptions.RunContinuationsAsynchronously);
                slot.InFlight = completion.Task;
                _ = CompleteLoadAsync(runtime, slot, completion);
                inFlight = completion.Task;
            }
        }

        return await inFlight.WaitAsync(cancellationToken);
    }

    private async Task CompleteLoadAsync(
        AccountRuntime runtime,
        QuotaCacheSlot slot,
        TaskCompletionSource<DashboardQuota> completion)
    {
        try
        {
            completion.TrySetResult(await LoadAndStoreAsync(runtime, slot));
        }
        catch (Exception exception)
        {
            completion.TrySetException(exception);
        }
    }

    private QuotaCacheSlot GetSlot(AccountRuntime runtime)
    {
        lock (_gate)
        {
            return _slots.GetValue(runtime, static _ => new QuotaCacheSlot());
        }
    }

    private async Task<DashboardQuota> LoadAndStoreAsync(AccountRuntime runtime, QuotaCacheSlot slot)
    {
        try
        {
            using var timeoutSource = new CancellationTokenSource(_timeout, _timeProvider);
            Task<CopilotUsage> loadTask = _loader(runtime, timeoutSource.Token);
            CopilotUsage usage = await loadTask.WaitAsync(timeoutSource.Token);
            DateTimeOffset fetchedAt = _timeProvider.GetUtcNow();
            DashboardQuota value = DashboardQuotaProjection.FromUsage(usage, fetchedAt);
            lock (slot.Gate)
            {
                slot.Cached = new DashboardQuotaCacheEntry(value, fetchedAt + _ttl);
            }

            return value;
        }
        catch (Exception)
        {
            DateTimeOffset now = _timeProvider.GetUtcNow();
            DashboardQuota value;
            lock (slot.Gate)
            {
                value = slot.Cached is { } last
                    ? last.Value with { Status = "stale" }
                    : new DashboardQuota { Status = "unavailable" };
                slot.Cached = new DashboardQuotaCacheEntry(value, now + _ttl);
            }

            return value;
        }
        finally
        {
            lock (slot.Gate)
            {
                slot.InFlight = null;
            }
        }
    }

    private sealed class QuotaCacheSlot
    {
        public Lock Gate { get; } = new();
        public DashboardQuotaCacheEntry? Cached { get; set; }
        public Task<DashboardQuota>? InFlight { get; set; }
    }
}
