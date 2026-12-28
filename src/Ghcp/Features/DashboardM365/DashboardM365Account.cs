using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardM365;

public sealed class DashboardM365Account
{
    [JsonPropertyName("upn")]
    public required string Upn { get; init; }

    [JsonPropertyName("homeAccountId")]
    public required string HomeAccountId { get; init; }

    [JsonPropertyName("environment")]
    public required string Environment { get; init; }
}
