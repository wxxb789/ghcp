using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardM365;

public sealed class DashboardM365Client
{
    [JsonPropertyName("baseUrl")]
    public required string BaseUrl { get; init; }

    [JsonPropertyName("model")]
    public required string Model { get; init; }
}
