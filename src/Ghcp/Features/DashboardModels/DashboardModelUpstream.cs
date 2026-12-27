using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardModels;

public sealed class DashboardModelUpstream
{
    [JsonPropertyName("endpoints")]
    public required IReadOnlyList<string> Endpoints { get; init; }

    [JsonPropertyName("capabilities")]
    public required DashboardModelCapabilities Capabilities { get; init; }

    [JsonPropertyName("policy")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DashboardModelPolicy? Policy { get; init; }

    [JsonPropertyName("billing")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DashboardModelBilling? Billing { get; init; }
}
