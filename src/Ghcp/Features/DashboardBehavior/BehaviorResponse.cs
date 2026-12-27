using System.Text.Json.Serialization;
using Ghcp.Kernel.DashboardWire;

namespace Ghcp.Features.DashboardBehavior;

public sealed class BehaviorResponse : DashboardEnvelope
{
    [JsonPropertyName("modelRouting")]
    public required DashboardBehaviorModelRouting ModelRouting { get; init; }

    [JsonPropertyName("strategies")]
    public required DashboardBehaviorStrategies Strategies { get; init; }

    [JsonPropertyName("parameterHandling")]
    public required DashboardBehaviorParameterHandling ParameterHandling { get; init; }

    [JsonPropertyName("contextManagement")]
    public required DashboardBehaviorContextManagement ContextManagement { get; init; }

    [JsonPropertyName("toolCompatibility")]
    public required DashboardBehaviorToolCompatibility ToolCompatibility { get; init; }

    [JsonPropertyName("effects")]
    public required IReadOnlyList<BehaviorEffect> Effects { get; init; }
}
