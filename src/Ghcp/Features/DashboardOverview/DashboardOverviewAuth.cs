using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardOverview;

public sealed class DashboardOverviewAuth
{
    [JsonPropertyName("upstream")]
    public string Upstream { get; init; } = "github";

    [JsonPropertyName("identity")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Identity { get; init; }

    [JsonPropertyName("github")]
    public required DashboardGithubHealth Github { get; init; }

    [JsonPropertyName("copilot")]
    public required DashboardCopilotHealth Copilot { get; init; }

    [JsonPropertyName("accounts")]
    public required DashboardOverviewAccounts Accounts { get; init; }
}
