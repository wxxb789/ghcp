using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardModels;

public sealed class DashboardModelBilling
{
    [JsonPropertyName("tokenPrices")]
    public required DashboardTokenPrices TokenPrices { get; init; }
}
