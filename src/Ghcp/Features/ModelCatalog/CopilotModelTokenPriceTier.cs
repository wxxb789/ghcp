using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ghcp.Features.ModelCatalog;

public sealed class CopilotModelTokenPriceTier
{
    [JsonPropertyName("input_price")]
    public JsonElement InputPrice { get; set; }

    [JsonPropertyName("output_price")]
    public JsonElement OutputPrice { get; set; }

    [JsonPropertyName("cache_read_price")]
    public JsonElement CacheReadPrice { get; set; }

    [JsonPropertyName("cache_write_price")]
    public JsonElement CacheWritePrice { get; set; }

    [JsonPropertyName("image_input_price")]
    public JsonElement ImageInputPrice { get; set; }

    [JsonPropertyName("image_output_price")]
    public JsonElement ImageOutputPrice { get; set; }

    [JsonPropertyName("max_prompt_tokens")]
    public JsonElement MaxPromptTokens { get; set; }
}
