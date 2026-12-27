using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardOverview;

public sealed class DashboardCopilotHealth
{
    [JsonPropertyName("status")]
    public required string Status { get; init; }

    [JsonPropertyName("modelsLoaded")]
    public bool ModelsLoaded { get; init; }

    [JsonPropertyName("expiresAt")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExpiresAt { get; init; }

    [JsonPropertyName("lastRefreshAt")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LastRefreshAt { get; init; }

    [JsonPropertyName("lastRefreshSucceeded")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LastRefreshSucceeded { get; init; }
}
