using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardModels;

public sealed class DashboardVisionLimits
{
    [JsonPropertyName("max_prompt_image_size")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? MaxPromptImageSize { get; init; }

    [JsonPropertyName("max_prompt_images")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? MaxPromptImages { get; init; }

    [JsonPropertyName("supported_media_types")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? SupportedMediaTypes { get; init; }
}
