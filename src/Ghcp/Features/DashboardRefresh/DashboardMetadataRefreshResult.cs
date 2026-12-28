using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardRefresh;

/// <summary>The refresher result payload (<c>metadata-refresh.ts:16-19</c>) before envelope fields.</summary>
public sealed class DashboardMetadataRefreshResult
{
    [JsonPropertyName("status")]
    public required string Status { get; init; }

    [JsonPropertyName("accounts")]
    public required IReadOnlyList<DashboardMetadataRefreshAccount> Accounts { get; init; }
}
