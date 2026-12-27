using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardBehavior;

public sealed class DashboardBehaviorModelRouting
{
    [JsonPropertyName("rewrites")]
    public required IReadOnlyList<DashboardBehaviorRewrite> Rewrites { get; init; }

    [JsonPropertyName("autoCorrect")]
    public required DashboardBehaviorAutoCorrect AutoCorrect { get; init; }

    [JsonPropertyName("compact")]
    public required DashboardBehaviorCompact Compact { get; init; }

    [JsonPropertyName("familyFallbacks")]
    public required DashboardBehaviorFamilyFallbackValues FamilyFallbacks { get; init; }

    [JsonPropertyName("overloadFallbacks")]
    public required Dictionary<string, string> OverloadFallbacks { get; init; }
}
