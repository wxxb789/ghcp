namespace Ghcp.Features.DashboardOverview;

public sealed record DashboardQuotaCacheEntry(DashboardQuota Value, DateTimeOffset ExpiresAt);
