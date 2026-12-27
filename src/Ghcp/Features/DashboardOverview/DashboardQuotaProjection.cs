using Ghcp.Features.UsageStatus;
using Ghcp.Kernel.DashboardWire;

namespace Ghcp.Features.DashboardOverview;

public static class DashboardQuotaProjection
{
    public static DashboardQuota FromUsage(CopilotUsage usage, DateTimeOffset fetchedAt)
    {
        ArgumentNullException.ThrowIfNull(usage);
        return new DashboardQuota
        {
            Status = "ok",
            FetchedAt = DashboardEnvelope.FormatTimestamp(fetchedAt),
            Plan = usage.Plan,
            ResetDate = usage.ResetDate,
            Chat = ToDetail(usage.Chat),
            Completions = ToDetail(usage.Completions),
            PremiumInteractions = ToDetail(usage.Premium),
        };
    }

    private static DashboardQuotaDetail? ToDetail(CopilotQuota? quota) => quota is null
        ? null
        : new DashboardQuotaDetail
        {
            Entitlement = quota.Entitlement,
            Remaining = quota.Remaining,
            PercentRemaining = quota.PercentRemaining,
            Unlimited = quota.Unlimited,
            OveragePermitted = quota.OveragePermitted,
        };
}
