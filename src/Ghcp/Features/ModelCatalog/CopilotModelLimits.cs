using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ghcp.Features.ModelCatalog;

public sealed class CopilotModelLimits
{
    [JsonPropertyName("max_context_window_tokens")]
    public JsonElement MaxContextWindowTokens { get; set; }

    [JsonPropertyName("max_output_tokens")]
    public JsonElement MaxOutputTokens { get; set; }

    [JsonPropertyName("max_prompt_tokens")]
    public JsonElement MaxPromptTokens { get; set; }

    [JsonPropertyName("max_inputs")]
    public JsonElement MaxInputs { get; set; }

    [JsonPropertyName("vision")]
    public CopilotModelVisionLimits? Vision { get; set; }
}
