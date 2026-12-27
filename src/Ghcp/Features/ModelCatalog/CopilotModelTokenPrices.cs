using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ghcp.Features.ModelCatalog;

public sealed class CopilotModelTokenPrices
{
    [JsonPropertyName("batch_size")]
    public JsonElement BatchSize { get; set; }

    [JsonPropertyName("default")]
    public CopilotModelTokenPriceTier? Default { get; set; }

    [JsonPropertyName("long_context")]
    public CopilotModelTokenPriceTier? LongContext { get; set; }
}
