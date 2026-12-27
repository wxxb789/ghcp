using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardBehavior;

public sealed class DashboardBehaviorStrategies
{
    [JsonPropertyName("messages")]
    public required IReadOnlyList<string> Messages { get; init; }

    [JsonPropertyName("responses")]
    public required IReadOnlyList<string> Responses { get; init; }

    [JsonPropertyName("chatCompletions")]
    public required IReadOnlyList<string> ChatCompletions { get; init; }
}
