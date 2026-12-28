using Ghcp.Features.AccountRouting;
using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Kernel.DashboardWire;
using Target = Ghcp.Features.M365Target.M365Target;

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
        if (runtime.TargetKind == AccountTargetKind.M365)
        {
            return BuildM365(runtime, now);
        }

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

    public static string? M365Identity(AccountRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        if (runtime.Bearer is not Target target)
        {
            return null;
        }

        string? username = target.Username;
        if (!string.IsNullOrEmpty(username))
        {
            return username;
        }

        string? upn = target.Options.Upn;
        return string.IsNullOrEmpty(upn) ? null : upn;
    }

    public static string M365Tenant(AccountRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        if (runtime.Bearer is Target target && !string.IsNullOrEmpty(target.Tenant))
        {
            return target.Tenant;
        }

        return "Microsoft 365";
    }

    private static DashboardAccountHealth BuildM365(AccountRuntime runtime, DateTimeOffset now)
    {
        bool modelsLoaded = runtime.Catalog.IsLoaded;
        Target? target = runtime.Bearer as Target;
        bool available = runtime.M365 is null || runtime.M365.IsReady;
        DateTimeOffset? expiresAt = target?.TokenExpiresAt;
        bool copilotConfigured = expiresAt is not null;
        bool copilotExpired = expiresAt is { } expiry && expiry <= now;
        bool copilotHealthy = copilotConfigured
            && modelsLoaded
            && !copilotExpired
            && available;
        DashboardGithubHealth github = new()
        {
            Status = "not_applicable",
            Login = null,
            LastValidatedAt = null,
            AccountType = string.IsNullOrEmpty(runtime.AccountType) ? "individual" : runtime.AccountType,
        };
        DashboardCopilotHealth copilot = new()
        {
            Status = copilotConfigured ? (copilotHealthy ? "ok" : "degraded") : "missing",
            ModelsLoaded = modelsLoaded,
            ExpiresAt = DashboardEnvelope.FormatTimestamp(expiresAt),
            LastRefreshAt = null,
            LastRefreshSucceeded = null,
        };
        return new DashboardAccountHealth(
            copilotHealthy ? "ok" : "degraded",
            github,
            copilot,
            new DashboardQuota { Status = "not_applicable" });
    }
}
