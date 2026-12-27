using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardBehavior;

public sealed class DashboardBehaviorAutoCorrect
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; init; }
}
