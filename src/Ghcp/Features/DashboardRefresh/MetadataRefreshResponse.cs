using System.Text.Json.Serialization;
using Ghcp.Kernel.DashboardWire;

namespace Ghcp.Features.DashboardRefresh;

/// <summary>The <c>POST /dashboard/api/refresh</c> envelope response.</summary>
public sealed class MetadataRefreshResponse : DashboardEnvelope
{
    [JsonPropertyName("status")]
    public required string Status { get; init; }

    [JsonPropertyName("accounts")]
    public required IReadOnlyList<DashboardMetadataRefreshAccount> Accounts { get; init; }
}
