using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardM365;

public sealed class DashboardM365RoutingRow
{
    [JsonPropertyName("target")]
    public required string Target { get; init; }

    [JsonPropertyName("hostname")]
    public required string Hostname { get; init; }

    [JsonPropertyName("kind")]
    public string Kind { get; init; } = "github";

    [JsonPropertyName("isDefault")]
    public bool IsDefault { get; init; }
}
