using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardBehavior;

public sealed class BehaviorEffect
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("category")]
    public required string Category { get; init; }

    [JsonPropertyName("label")]
    public required string Label { get; init; }

    [JsonPropertyName("count")]
    public int Count { get; init; }
}
