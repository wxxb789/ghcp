using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardRefresh;

/// <summary>One metadata source status row of the refresh response.</summary>
public sealed class DashboardMetadataStatus
{
    [JsonPropertyName("status")]
    public required string Status { get; init; }
}
