using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardRefresh;

/// <summary>Per-account metadata refresh result (<c>metadata-refresh.ts:9-14</c>).</summary>
public sealed class DashboardMetadataRefreshAccount
{
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    [JsonPropertyName("github")]
    public required DashboardMetadataStatus Github { get; init; }

    [JsonPropertyName("models")]
    public required DashboardMetadataStatus Models { get; init; }

    [JsonPropertyName("quota")]
    public required DashboardMetadataStatus Quota { get; init; }
}
