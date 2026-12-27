using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardOverview;

public sealed class DashboardGithubHealth
{
    [JsonPropertyName("status")]
    public required string Status { get; init; }

    [JsonPropertyName("login")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Login { get; init; }

    [JsonPropertyName("lastValidatedAt")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LastValidatedAt { get; init; }

    [JsonPropertyName("accountType")]
    public required string AccountType { get; init; }
}
