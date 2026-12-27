using Ghcp.Features.AccountRegistry;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.RequestActivity;
using Ghcp.Features.UpstreamAdmission;
using Ghcp.Kernel.DashboardWire;
using Ghcp.Kernel.GhcpVersion;

namespace Ghcp.Features.DashboardOverview;

public sealed class DashboardOverviewHandler
{
    private readonly AccountRuntimeAccessor _runtimes;
    private readonly RequestActivityStore _store;
    private readonly DashboardQuotaCache _quotaCache;
    private readonly AccountRegistryAccessor _accounts;
    private readonly TimeProvider _timeProvider;
    private readonly DateTimeOffset _startedAt;

    public DashboardOverviewHandler(
        AccountRuntimeAccessor runtimes,
        RequestActivityStore store,
        DashboardQuotaCache quotaCache,
        AccountRegistryAccessor accounts,
        TimeProvider timeProvider,
        DateTimeOffset startedAt)
    {
        ArgumentNullException.ThrowIfNull(runtimes);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(quotaCache);
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _runtimes = runtimes;
        _store = store;
        _quotaCache = quotaCache;
        _accounts = accounts;
        _timeProvider = timeProvider;
        _startedAt = startedAt;
    }

    public async Task<DashboardOverviewResponse> BuildAsync(CancellationToken cancellationToken = default)
    {
        AccountRuntime runtime = _runtimes.Current;
        DateTimeOffset now = _timeProvider.GetUtcNow();
        DashboardAccountHealth health = await BuildAccountHealthAsync(runtime, now, cancellationToken);
        RequestActivitySummary activity = _store.Summary();
        UpstreamAdmissionSnapshot queue = runtime.Queue.Snapshot();

        string currentAccount;
        string defaultAccount;
        int totalAccounts;
        if (_accounts.Current is null)
        {
            currentAccount = runtime.Name;
            defaultAccount = runtime.Name;
            totalAccounts = 1;
        }
        else
        {
            AccountSnapshot snapshot = _accounts.Snapshot();
            currentAccount = runtime.Name;
            defaultAccount = snapshot.Routing.DefaultAccount;
            totalAccounts = snapshot.Accounts.Count;
        }

        long uptimeMs = Math.Max(0, (long)(now - _startedAt).TotalMilliseconds);
        return new DashboardOverviewResponse
        {
            SchemaVersion = DashboardEnvelope.CurrentSchemaVersion,
            GeneratedAt = DashboardEnvelope.FormatTimestamp(now),
            Status = health.Status,
            Version = GhcpVersion.Informational,
            StartedAt = DashboardEnvelope.FormatTimestamp(_startedAt),
            UptimeMs = uptimeMs,
            Auth = new DashboardOverviewAuth
            {
                Upstream = "github",
                Identity = runtime.GitHubLogin,
                Github = health.Github,
                Copilot = health.Copilot,
                Accounts = new DashboardOverviewAccounts
                {
                    CurrentAccount = currentAccount,
                    DefaultAccount = defaultAccount,
                    TotalAccounts = totalAccounts,
                },
            },
            Quota = health.Quota,
            Activity = new DashboardOverviewActivity
            {
                ActiveRequests = activity.Active,
                RecentRequests = activity.Recent,
                Started = activity.Totals.Started,
                Completed = activity.Totals.Completed,
                Failed = activity.Totals.Failed,
                Aborted = activity.Totals.Aborted,
                UpstreamQueue = new DashboardUpstreamQueueSnapshot
                {
                    Active = queue.Active,
                    Concurrency = queue.Concurrency,
                    Pending = queue.Pending,
                    MaxPending = queue.MaxPending,
                    AccountCooldown = queue.AccountCooldown,
                    ModelCooldowns = queue.ModelCooldowns,
                },
            },
        };
    }

    private async Task<DashboardAccountHealth> BuildAccountHealthAsync(
        AccountRuntime runtime,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        bool modelsLoaded = runtime.Catalog.IsLoaded;
        CopilotBearerSource? bearer = runtime.Bearer as CopilotBearerSource;
        bool copilotConfigured = bearer?.CurrentToken is not null;
        DateTimeOffset? expiresAt = bearer?.ExpiresAt;
        bool copilotExpired = expiresAt is { } expiry && expiry <= now;
        bool? lastRefreshSucceeded = bearer?.LastRefreshSucceeded;
        bool copilotHealthy = copilotConfigured
            && modelsLoaded
            && !copilotExpired
            && lastRefreshSucceeded != false;

        bool githubConfigured = !string.IsNullOrEmpty(runtime.GitHubToken);
        string githubStatus = githubConfigured
            ? runtime.GitHubValidatedAt is not null ? "ok" : "unknown"
            : "missing";
        DashboardGithubHealth github = new()
        {
            Status = githubStatus,
            Login = runtime.GitHubLogin,
            LastValidatedAt = DashboardEnvelope.FormatTimestamp(runtime.GitHubValidatedAt),
            AccountType = string.IsNullOrEmpty(runtime.AccountType) ? "individual" : runtime.AccountType,
        };
        DashboardCopilotHealth copilot = new()
        {
            Status = copilotConfigured ? (copilotHealthy ? "ok" : "degraded") : "missing",
            ModelsLoaded = modelsLoaded,
            ExpiresAt = DashboardEnvelope.FormatTimestamp(expiresAt),
            LastRefreshAt = DashboardEnvelope.FormatTimestamp(bearer?.LastRefreshAt),
            LastRefreshSucceeded = lastRefreshSucceeded,
        };
        DashboardQuota quota = githubConfigured
            ? await _quotaCache.GetAsync(runtime, cancellationToken)
            : new DashboardQuota { Status = "unavailable" };
        return new DashboardAccountHealth(
            copilotHealthy ? "ok" : "degraded",
            github,
            copilot,
            quota);
    }
}
