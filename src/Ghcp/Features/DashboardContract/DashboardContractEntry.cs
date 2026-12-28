namespace Ghcp.Features.DashboardContract;

/// <summary>One checked-in dashboard contract schema snapshot.</summary>
public sealed class DashboardContractEntry
{
    public required string FileName { get; init; }

    public required Type RootType { get; init; }

    public bool RequiresEnvelope { get; init; }

    public IReadOnlyList<Type> RequestBodyTypes { get; init; } = [];
}
