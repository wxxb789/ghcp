using System.Text.Json.Serialization;

namespace Ghcp.Kernel.DashboardWire;

public sealed class DashboardErrorBody
{
    [JsonPropertyName("error")]
    public required DashboardError Error { get; init; }
}
