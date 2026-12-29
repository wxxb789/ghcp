using Ghcp.Features.AccountRegistry;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.DashboardOverview;

namespace Ghcp.Features.DashboardRefresh;

/// <summary>
/// Coalescing metadata refresher (<c>src/routes/dashboard/metadata-refresh.ts</c>): one 5 s
/// timeout per account, sources bound to the account runtime, stale/unavailable status mapping
/// and ok/partial/unavailable aggregate status.
/// </summary>
public sealed class DashboardMetadataRefresher
{
    public const string TimeoutMessage = "Dashboard metadata refresh timed out.";
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

    private readonly DashboardMetadataRefreshDependencies _dependencies;
    private readonly AccountRuntimeAccessor _runtimes;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _timeout;
    private readonly Lock _gate = new();
    private InFlightRefresh? _inFlight;
    private PendingRefresh? _pending;

    public DashboardMetadataRefresher(
        DashboardMetadataRefreshDependencies dependencies,
        AccountRuntimeAccessor runtimes,
        TimeProvider? timeProvider = null,
        TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(dependencies);
        ArgumentNullException.ThrowIfNull(runtimes);
        _dependencies = dependencies;
        _runtimes = runtimes;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _timeout = timeout ?? DefaultTimeout;
    }

    public Task<DashboardMetadataRefreshResult> Refresh(
        IReadOnlyList<AccountSnapshotEntry> accounts,
        DashboardQuotaCache quotaCache)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(quotaCache);
        AccountSnapshotEntry[] input = [.. accounts];
        string fingerprint = AccountFingerprint(input);
        PendingRefresh? forwardPending = null;
        Task<DashboardMetadataRefreshResult>? forwardNext = null;
        Task<DashboardMetadataRefreshResult> result;
        lock (_gate)
        {
            while (_inFlight is { } completed && completed.Task.IsCompleted)
            {
                (PendingRefresh? pending, Task<DashboardMetadataRefreshResult>? next) =
                    SettleInFlightLocked(completed.Task);
                if (pending is not null && next is not null)
                {
                    forwardPending = pending;
                    forwardNext = next;
                }
            }

            if (_inFlight is { } inFlight
                && string.Equals(inFlight.Fingerprint, fingerprint, StringComparison.Ordinal)
                && SameRuntimes(inFlight.Accounts, input))
            {
                result = inFlight.Task;
            }
            else if (_pending is { } pending)
            {
                pending.Replace(input, fingerprint, quotaCache);
                result = pending.Task;
            }
            else if (_inFlight is not null)
            {
                var queued = new PendingRefresh(input, fingerprint, quotaCache);
                _pending = queued;
                result = queued.Task;
            }
            else
            {
                result = StartRefreshLocked(input, quotaCache, fingerprint);
            }
        }

        if (forwardPending is not null && forwardNext is not null)
        {
            _ = ForwardAsync(forwardNext, forwardPending);
        }

        return result;
    }

    internal static string AggregateStatus(IReadOnlyList<DashboardMetadataRefreshAccount> accounts)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        var statuses = new List<string>(accounts.Count * 3);
        foreach (DashboardMetadataRefreshAccount account in accounts)
        {
            statuses.Add(account.Github.Status);
            statuses.Add(account.Models.Status);
            statuses.Add(account.Quota.Status);
        }

        statuses.RemoveAll(static status =>
            string.Equals(status, "not_applicable", StringComparison.Ordinal));
        if (statuses.Count == 0 || statuses.TrueForAll(static status => string.Equals(status, "ok", StringComparison.Ordinal)))
        {
            return "ok";
        }

        return statuses.Exists(static status => status is "ok" or "stale") ? "partial" : "unavailable";
    }

    private Task<DashboardMetadataRefreshResult> StartRefreshLocked(
        AccountSnapshotEntry[] snapshotAccounts,
        DashboardQuotaCache quotaCache,
        string fingerprint)
    {
        Task<DashboardMetadataRefreshResult> refresh = RefreshCoreAsync(snapshotAccounts, quotaCache);
        _inFlight = new InFlightRefresh(snapshotAccounts, fingerprint, refresh);
        _ = refresh.ContinueWith(
            static (completed, state) => ((DashboardMetadataRefresher)state!).StartPendingCompleted(completed),
            this,
            CancellationToken.None,
            TaskContinuationOptions.None,
            TaskScheduler.Default);
        return refresh;
    }

    private void StartPendingCompleted(Task<DashboardMetadataRefreshResult> completed)
    {
        PendingRefresh? pending = null;
        Task<DashboardMetadataRefreshResult>? next = null;
        lock (_gate)
        {
            (pending, next) = SettleInFlightLocked(completed);
        }

        if (pending is not null && next is not null)
        {
            _ = ForwardAsync(next, pending);
        }
    }

    private (
        PendingRefresh? Pending,
        Task<DashboardMetadataRefreshResult>? Next) SettleInFlightLocked(
        Task<DashboardMetadataRefreshResult> completed)
    {
        if (_inFlight is null || !ReferenceEquals(_inFlight.Task, completed))
        {
            return (null, null);
        }

        _inFlight = null;
        PendingRefresh? pending = _pending;
        _pending = null;
        if (pending is null)
        {
            return (null, null);
        }

        Task<DashboardMetadataRefreshResult> next =
            StartRefreshLocked(pending.Accounts, pending.QuotaCache, pending.Fingerprint);
        return (pending, next);
    }

    private static async Task ForwardAsync(
        Task<DashboardMetadataRefreshResult> next,
        PendingRefresh pending)
    {
        try
        {
            pending.Completion.TrySetResult(await next.ConfigureAwait(false));
        }
        catch (Exception exception)
        {
            pending.Completion.TrySetException(exception);
        }
    }

    private async Task<DashboardMetadataRefreshResult> RefreshCoreAsync(
        AccountSnapshotEntry[] accounts,
        DashboardQuotaCache quotaCache)
    {
        DashboardMetadataRefreshAccount[] refreshed = await Task.WhenAll(
            accounts.Select(account => RefreshAccountAsync(account, quotaCache))).ConfigureAwait(false);
        return new DashboardMetadataRefreshResult
        {
            Status = AggregateStatus(refreshed),
            Accounts = refreshed,
        };
    }

    private async Task<DashboardMetadataRefreshAccount> RefreshAccountAsync(
        AccountSnapshotEntry account,
        DashboardQuotaCache quotaCache)
    {
        using IDisposable bind = _runtimes.Bind(account.Runtime);
        using var timeout = new CancellationTokenSource();
        using ITimer timer = _timeProvider.CreateTimer(
            static state =>
            {
                var source = (CancellationTokenSource)state!;
                try
                {
                    source.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
                catch (AggregateException)
                {
                }
            },
            timeout,
            _timeout,
            Timeout.InfiniteTimeSpan);

        bool isM365 = account.Runtime.TargetKind == AccountTargetKind.M365;
        Task<bool>? githubTask = isM365
            ? null
            : RunSourceAsync(
                token => _dependencies.RefreshGitHubIdentity.RefreshAsync(token),
                timeout.Token);
        Task<DashboardQuota>? quotaTask = isM365
            ? null
            : quotaCache.RefreshAsync(account.Runtime, timeout.Token);
        Task<bool> modelsTask = RunSourceAsync(
            token => _dependencies.RefreshModels.RefreshAsync(token),
            timeout.Token);

        bool githubOk = githubTask is null || await githubTask.ConfigureAwait(false);
        bool modelsOk = await modelsTask.ConfigureAwait(false);
        string quotaStatus;
        if (isM365)
        {
            quotaStatus = "not_applicable";
        }
        else
        {
            try
            {
                DashboardQuota quota = await quotaTask!.ConfigureAwait(false);
                quotaStatus = quota.Status;
            }
            catch (Exception)
            {
                // The metadata deadline (or a caller abort) cancelled the wait, not the cached value:
                // report the last known quota instead of a cold "unavailable".
                quotaStatus = quotaCache.Cached(account.Runtime)?.Status ?? "unavailable";
            }
        }

        string githubStatus = isM365
            ? "not_applicable"
            : githubOk
                ? "ok"
                : account.Runtime.GitHubValidatedAt is not null ? "stale" : "unavailable";
        string modelsStatus = modelsOk
            ? "ok"
            : account.Runtime.Catalog.IsLoaded ? "stale" : "unavailable";
        return new DashboardMetadataRefreshAccount
        {
            Name = account.Name,
            Github = new DashboardMetadataStatus { Status = githubStatus },
            Models = new DashboardMetadataStatus { Status = modelsStatus },
            Quota = new DashboardMetadataStatus { Status = quotaStatus },
        };
    }

    private static async Task<bool> RunSourceAsync(
        Func<CancellationToken, Task> invoke,
        CancellationToken timeoutToken)
    {
        Task sourceTask;
        try
        {
            sourceTask = invoke(timeoutToken);
        }
        catch (Exception)
        {
            return false;
        }

        try
        {
            await sourceTask.WaitAsync(timeoutToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception)
        {
            if (!sourceTask.IsCompleted)
            {
                _ = ObserveAsync(sourceTask);
            }

            return false;
        }
    }

    private static async Task ObserveAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception)
        {
        }
    }

    private static bool SameRuntimes(
        AccountSnapshotEntry[] left,
        AccountSnapshotEntry[] right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        for (int index = 0; index < left.Length; index++)
        {
            if (!ReferenceEquals(left[index].Runtime, right[index].Runtime))
            {
                return false;
            }
        }

        return true;
    }

    private static string AccountFingerprint(AccountSnapshotEntry[] accounts) =>
        string.Join(
            '\u0001',
            accounts
                .Select(static account => account.Name + "\0" + account.Hostname)
                .OrderBy(static value => value, StringComparer.Ordinal));

    private sealed record InFlightRefresh(
        AccountSnapshotEntry[] Accounts,
        string Fingerprint,
        Task<DashboardMetadataRefreshResult> Task);

    private sealed class PendingRefresh
    {
        public PendingRefresh(
            AccountSnapshotEntry[] accounts,
            string fingerprint,
            DashboardQuotaCache quotaCache)
        {
            Accounts = accounts;
            Fingerprint = fingerprint;
            QuotaCache = quotaCache;
        }

        public AccountSnapshotEntry[] Accounts { get; private set; }

        public string Fingerprint { get; private set; }

        public DashboardQuotaCache QuotaCache { get; private set; }

        public TaskCompletionSource<DashboardMetadataRefreshResult> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<DashboardMetadataRefreshResult> Task => Completion.Task;

        public void Replace(
            AccountSnapshotEntry[] accounts,
            string fingerprint,
            DashboardQuotaCache quotaCache)
        {
            Accounts = accounts;
            Fingerprint = fingerprint;
            QuotaCache = quotaCache;
        }
    }
}
