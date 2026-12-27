using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardBehavior;

public sealed class DashboardBehaviorRewrite
{
    [JsonPropertyName("from")]
    public required string From { get; init; }

    [JsonPropertyName("to")]
    public required string To { get; init; }
}
