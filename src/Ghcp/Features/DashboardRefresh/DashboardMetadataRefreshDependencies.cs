namespace Ghcp.Features.DashboardRefresh;

public sealed record DashboardMetadataRefreshDependencies(
    IAccountIdentityRefresher RefreshGitHubIdentity,
    IAccountModelRefresher RefreshModels);
