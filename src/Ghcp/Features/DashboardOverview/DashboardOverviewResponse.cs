using System.Text.Json.Serialization;
using Ghcp.Kernel.DashboardWire;

namespace Ghcp.Features.DashboardOverview;

public class DashboardOverviewResponse : DashboardEnvelope
{
    [JsonPropertyName("status")]
    public required string Status { get; init; }

    [JsonPropertyName("version")]
    public required string Version { get; init; }

    [JsonPropertyName("startedAt")]
    public required string StartedAt { get; init; }

    [JsonPropertyName("uptimeMs")]
    public long UptimeMs { get; init; }

    [JsonPropertyName("auth")]
    public required DashboardOverviewAuth Auth { get; init; }

    [JsonPropertyName("quota")]
    public required DashboardQuota Quota { get; init; }

    [JsonPropertyName("activity")]
    public required DashboardOverviewActivity Activity { get; init; }
}
