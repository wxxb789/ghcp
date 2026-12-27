using System.Text.Json.Serialization;
using Ghcp.Kernel.DashboardWire;

namespace Ghcp.Features.DashboardModels;

public sealed class DashboardModelsResponse : DashboardEnvelope
{
    [JsonPropertyName("target")]
    public required DashboardSelectedTarget Target { get; init; }

    [JsonPropertyName("targets")]
    public required IReadOnlyList<DashboardTargetProjection> Targets { get; init; }

    [JsonPropertyName("models")]
    public required IReadOnlyList<DashboardModel> Models { get; init; }
}
