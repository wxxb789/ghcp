namespace Ghcp.Features.DashboardModels;

public sealed class DashboardModelCatalog
{
    public required DashboardSelectedTarget Target { get; init; }

    public required IReadOnlyList<DashboardTargetProjection> Targets { get; init; }

    public required IReadOnlyList<DashboardModel> Models { get; init; }
}
