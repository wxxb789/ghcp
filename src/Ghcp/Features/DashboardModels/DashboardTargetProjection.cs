using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardModels;

public sealed class DashboardTargetProjection
{
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    [JsonPropertyName("hostname")]
    public required string Hostname { get; init; }

    [JsonPropertyName("upstream")]
    public string Upstream { get; init; } = "github";

    [JsonPropertyName("isDefault")]
    public bool IsDefault { get; init; }
}
