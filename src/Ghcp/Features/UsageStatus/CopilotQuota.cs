namespace Ghcp.Features.UsageStatus;

/// <summary>One quota snapshot (<c>quota_snapshots.*</c> in ghc-proxy's <c>types/github.ts</c>).</summary>
public sealed record CopilotQuota(
    double Entitlement,
    double Remaining,
    double PercentRemaining,
    bool? Unlimited = null,
    bool? OveragePermitted = null);
