using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardBehavior;

public sealed class DashboardBehaviorParameterHandling
{
    [JsonPropertyName("responsesFiltersReplaceDefault")]
    public bool ResponsesFiltersReplaceDefault { get; init; }

    [JsonPropertyName("responsesFilters")]
    public required IReadOnlyList<DashboardBehaviorParameterFilter> ResponsesFilters { get; init; }

    [JsonPropertyName("responsesOutputTokenFloor")]
    public int ResponsesOutputTokenFloor { get; init; }

    [JsonPropertyName("chatMaxCompletionTokenModels")]
    public required IReadOnlyList<string> ChatMaxCompletionTokenModels { get; init; }
}
