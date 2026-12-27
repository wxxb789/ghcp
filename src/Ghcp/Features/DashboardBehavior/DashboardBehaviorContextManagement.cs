using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardBehavior;

public sealed class DashboardBehaviorContextManagement
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; init; }

    [JsonPropertyName("models")]
    public required IReadOnlyList<string> Models { get; init; }

    [JsonPropertyName("autoCompactInput")]
    public bool AutoCompactInput { get; init; }

    [JsonPropertyName("defaultCompactThreshold")]
    public int DefaultCompactThreshold { get; init; }
}
