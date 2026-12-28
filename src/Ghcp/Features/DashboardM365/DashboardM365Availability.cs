using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardM365;

public sealed class DashboardM365Availability
{
    [JsonPropertyName("status")]
    public required string Status { get; init; }

    [JsonPropertyName("cause")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Cause { get; init; }
}
