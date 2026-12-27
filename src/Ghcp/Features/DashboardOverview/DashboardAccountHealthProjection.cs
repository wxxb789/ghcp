using Ghcp.Features.AccountRouting;
using Ghcp.Features.CopilotTokenExchange;

namespace Ghcp.Features.DashboardOverview;

/// <summary>
/// Per-account GitHub/Copilot/quota health projection shared by the overview handler and the
/// account list route; reads the runtime's own bearer/catalog and the quota cache bound to that
/// runtime, and never exposes tokens or raw upstream errors.
/// </summary>
public static class DashboardAccountHealthProjection
{
    public static async Task<DashboardAccountHealth> BuildAsync(
        AccountRuntime runtime,
        DateTimeOffset now,
        DashboardQuotaCache quotaCache,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(quotaCache);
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
            LastValidatedAt = Ghcp.Kernel.DashboardWire.DashboardEnvelope.FormatTimestamp(runtime.GitHubValidatedAt),
            AccountType = string.IsNullOrEmpty(runtime.AccountType) ? "individual" : runtime.AccountType,
        };
        DashboardCopilotHealth copilot = new()
        {
            Status = copilotConfigured ? (copilotHealthy ? "ok" : "degraded") : "missing",
            ModelsLoaded = modelsLoaded,
            ExpiresAt = Ghcp.Kernel.DashboardWire.DashboardEnvelope.FormatTimestamp(expiresAt),
            LastRefreshAt = Ghcp.Kernel.DashboardWire.DashboardEnvelope.FormatTimestamp(bearer?.LastRefreshAt),
            LastRefreshSucceeded = lastRefreshSucceeded,
        };
        DashboardQuota quota = githubConfigured
            ? await quotaCache.GetAsync(runtime, cancellationToken)
            : new DashboardQuota { Status = "unavailable" };
        return new DashboardAccountHealth(
            copilotHealthy ? "ok" : "degraded",
            github,
            copilot,
            quota);
    }
}
