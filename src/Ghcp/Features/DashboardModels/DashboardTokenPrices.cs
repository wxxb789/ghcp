using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardModels;

public sealed class DashboardTokenPrices
{
    [JsonPropertyName("batchSize")]
    public double BatchSize { get; init; }

    [JsonPropertyName("default")]
    public required DashboardTokenPriceTier Default { get; init; }

    [JsonPropertyName("longContext")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DashboardTokenPriceTier? LongContext { get; init; }
}
