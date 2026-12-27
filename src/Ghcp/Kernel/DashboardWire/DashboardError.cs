using System.Text.Json.Serialization;

namespace Ghcp.Kernel.DashboardWire;

public sealed class DashboardError
{
    [JsonPropertyName("message")]
    public required string Message { get; init; }

    [JsonPropertyName("type")]
    public required string Type { get; init; }
}
