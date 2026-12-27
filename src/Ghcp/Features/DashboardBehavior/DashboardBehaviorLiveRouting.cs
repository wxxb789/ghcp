namespace Ghcp.Features.DashboardBehavior;

public sealed record DashboardBehaviorLiveRouting(
    bool AutoCorrectEnabled,
    DashboardBehaviorFamilyFallbacks FamilyFallbacks);
