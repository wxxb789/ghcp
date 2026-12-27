using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardBehavior;

public sealed class DashboardBehaviorToolCompatibility
{
    [JsonPropertyName("responsesChatCompletionsFallback")]
    public bool ResponsesChatCompletionsFallback { get; init; }

    [JsonPropertyName("functionApplyPatch")]
    public bool FunctionApplyPatch { get; init; }

    [JsonPropertyName("remoteResponsesImageUrlsRejected")]
    public bool RemoteResponsesImageUrlsRejected { get; init; }

    [JsonPropertyName("unresolvableResponsesItemsFiltered")]
    public bool UnresolvableResponsesItemsFiltered { get; init; }
}
