namespace Ghcp.Features.DashboardOverview;

public sealed record DashboardAccountHealth(
    string Status,
    DashboardGithubHealth Github,
    DashboardCopilotHealth Copilot,
    DashboardQuota Quota);
