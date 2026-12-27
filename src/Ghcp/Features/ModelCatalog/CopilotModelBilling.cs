using System.Text.Json.Serialization;

namespace Ghcp.Features.ModelCatalog;

public sealed class CopilotModelBilling
{
    [JsonPropertyName("token_prices")]
    public CopilotModelTokenPrices? TokenPrices { get; set; }
}
