using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardOverview;

public sealed class DashboardQuotaDetail
{
    [JsonPropertyName("entitlement")]
    public double Entitlement { get; init; }

    [JsonPropertyName("remaining")]
    public double Remaining { get; init; }

    [JsonPropertyName("percentRemaining")]
    public double PercentRemaining { get; init; }

    [JsonPropertyName("unlimited")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Unlimited { get; init; }

    [JsonPropertyName("overagePermitted")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? OveragePermitted { get; init; }
}
