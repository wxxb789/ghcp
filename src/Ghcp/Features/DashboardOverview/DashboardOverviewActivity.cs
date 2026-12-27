using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardOverview;

public sealed class DashboardOverviewActivity
{
    [JsonPropertyName("activeRequests")]
    public int ActiveRequests { get; init; }

    [JsonPropertyName("recentRequests")]
    public int RecentRequests { get; init; }

    [JsonPropertyName("started")]
    public int Started { get; init; }

    [JsonPropertyName("completed")]
    public int Completed { get; init; }

    [JsonPropertyName("failed")]
    public int Failed { get; init; }

    [JsonPropertyName("aborted")]
    public int Aborted { get; init; }

    [JsonPropertyName("upstreamQueue")]
    public required DashboardUpstreamQueueSnapshot UpstreamQueue { get; init; }
}
