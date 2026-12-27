using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardOverview;

public sealed record DashboardQuota
{
    [JsonPropertyName("status")]
    public required string Status { get; init; }

    [JsonPropertyName("fetchedAt")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FetchedAt { get; init; }

    [JsonPropertyName("plan")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Plan { get; init; }

    [JsonPropertyName("resetDate")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ResetDate { get; init; }

    [JsonPropertyName("chat")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DashboardQuotaDetail? Chat { get; init; }

    [JsonPropertyName("completions")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DashboardQuotaDetail? Completions { get; init; }

    [JsonPropertyName("premiumInteractions")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DashboardQuotaDetail? PremiumInteractions { get; init; }
}
