using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardModels;

public sealed class DashboardModelEffective
{
    [JsonPropertyName("defaultMessagesStrategy")]
    public required string DefaultMessagesStrategy { get; init; }

    [JsonPropertyName("nativeMessagesAvailable")]
    public bool NativeMessagesAvailable { get; init; }

    [JsonPropertyName("responsesAvailable")]
    public bool ResponsesAvailable { get; init; }

    [JsonPropertyName("nativeResponsesAvailable")]
    public bool NativeResponsesAvailable { get; init; }

    [JsonPropertyName("defaultResponsesStrategy")]
    public string? DefaultResponsesStrategy { get; init; }

    [JsonPropertyName("outputConfig")]
    public bool OutputConfig { get; init; }

    [JsonPropertyName("nativeStructuredOutput")]
    public bool NativeStructuredOutput { get; init; }

    [JsonPropertyName("messagesStructuredOutput")]
    public bool MessagesStructuredOutput { get; init; }

    [JsonPropertyName("toolCalls")]
    public bool ToolCalls { get; init; }

    [JsonPropertyName("vision")]
    public bool Vision { get; init; }

    [JsonPropertyName("adaptiveThinking")]
    public bool AdaptiveThinking { get; init; }

    [JsonPropertyName("reasoningEffort")]
    public required IReadOnlyList<string> ReasoningEffort { get; init; }

    [JsonPropertyName("responsesParameterFilters")]
    public required IReadOnlyList<string> ResponsesParameterFilters { get; init; }

    [JsonPropertyName("contextManagement")]
    public bool ContextManagement { get; init; }

    [JsonPropertyName("chatTokenParameter")]
    public required string ChatTokenParameter { get; init; }
}
