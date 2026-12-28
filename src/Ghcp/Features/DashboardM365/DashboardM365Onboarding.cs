using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardM365;

public sealed class DashboardM365Onboarding
{
    [JsonPropertyName("status")]
    public required string Status { get; init; }

    [JsonPropertyName("reason")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reason { get; init; }
}
