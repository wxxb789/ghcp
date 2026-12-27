using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardOverview;

public sealed class DashboardUpstreamQueueSnapshot
{
    [JsonPropertyName("active")]
    public int Active { get; init; }

    [JsonPropertyName("concurrency")]
    public long Concurrency { get; init; }

    [JsonPropertyName("pending")]
    public int Pending { get; init; }

    [JsonPropertyName("maxPending")]
    public int MaxPending { get; init; }

    [JsonPropertyName("accountCooldown")]
    public bool AccountCooldown { get; init; }

    [JsonPropertyName("modelCooldowns")]
    public int ModelCooldowns { get; init; }
}
