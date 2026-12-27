using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardModels;

public sealed class DashboardModelLimits
{
    [JsonPropertyName("max_context_window_tokens")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? MaxContextWindowTokens { get; init; }

    [JsonPropertyName("max_output_tokens")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? MaxOutputTokens { get; init; }

    [JsonPropertyName("max_prompt_tokens")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? MaxPromptTokens { get; init; }

    [JsonPropertyName("max_inputs")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? MaxInputs { get; init; }

    [JsonPropertyName("vision")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DashboardVisionLimits? Vision { get; init; }
}
