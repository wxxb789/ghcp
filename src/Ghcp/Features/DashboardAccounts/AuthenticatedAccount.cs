using Ghcp.Features.AccountRouting;

namespace Ghcp.Features.DashboardAccounts;

/// <summary>The authenticated GitHub token, its prepared runtime and the refresh-loop stop callback.</summary>
public sealed record AuthenticatedAccount(
    string GitHubToken,
    AccountRuntime Runtime,
    Action StopRefresh);
