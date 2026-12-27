using System.Text.Json.Serialization;
using Ghcp.Features.DashboardOverview;

namespace Ghcp.Features.DashboardAccounts;

/// <summary>One account row of <c>GET /dashboard/api/accounts</c> (<c>src/routes/dashboard/contract.ts:255-266</c>).</summary>
public sealed class DashboardAccount
{
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    [JsonPropertyName("hostname")]
    public required string Hostname { get; init; }

    [JsonPropertyName("isDefault")]
    public bool IsDefault { get; init; }

    [JsonPropertyName("upstream")]
    public string Upstream { get; init; } = "github";

    [JsonPropertyName("identity")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Identity { get; init; }

    [JsonPropertyName("tenant")]
    public required string Tenant { get; init; }

    [JsonPropertyName("github")]
    public required DashboardGithubHealth Github { get; init; }

    [JsonPropertyName("copilot")]
    public required DashboardCopilotHealth Copilot { get; init; }

    [JsonPropertyName("quota")]
    public required DashboardQuota Quota { get; init; }
}
