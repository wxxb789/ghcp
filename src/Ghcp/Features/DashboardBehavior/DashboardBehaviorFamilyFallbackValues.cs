using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardBehavior;

public sealed class DashboardBehaviorFamilyFallbackValues
{
    [JsonPropertyName("claudeOpus")]
    public required string ClaudeOpus { get; init; }

    [JsonPropertyName("claudeSonnet")]
    public required string ClaudeSonnet { get; init; }

    [JsonPropertyName("claudeHaiku")]
    public required string ClaudeHaiku { get; init; }
}
