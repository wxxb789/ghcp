using System.Text.Json.Serialization;
using Ghcp.Features.RequestActivity;
using Ghcp.Kernel.DashboardWire;

namespace Ghcp.Features.DashboardRequests;

public sealed class RequestsResponse : DashboardEnvelope
{
    [JsonPropertyName("capacity")]
    public int Capacity { get; init; }

    [JsonPropertyName("active")]
    public required IReadOnlyList<ObservedRequest> Active { get; init; }

    [JsonPropertyName("recent")]
    public required IReadOnlyList<ObservedRequest> Recent { get; init; }

    [JsonPropertyName("totals")]
    public required RequestActivityTotals Totals { get; init; }

    [JsonPropertyName("effectCounts")]
    public required Dictionary<string, int> EffectCounts { get; init; }
}
