using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ghcp.Features.ModelCatalog;

public sealed class CopilotModelVisionLimits
{
    [JsonPropertyName("max_prompt_image_size")]
    public JsonElement MaxPromptImageSize { get; set; }

    [JsonPropertyName("max_prompt_images")]
    public JsonElement MaxPromptImages { get; set; }

    [JsonPropertyName("supported_media_types")]
    public List<string>? SupportedMediaTypes { get; set; }
}
