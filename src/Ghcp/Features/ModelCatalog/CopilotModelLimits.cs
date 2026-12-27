using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ghcp.Features.ModelCatalog;

public sealed class CopilotModelLimits
{
    [JsonPropertyName("max_output_tokens")]
    public JsonElement MaxOutputTokens { get; set; }

    [JsonPropertyName("max_prompt_tokens")]
    public JsonElement MaxPromptTokens { get; set; }
}
