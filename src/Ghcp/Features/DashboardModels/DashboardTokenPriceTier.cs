using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardModels;

public sealed class DashboardTokenPriceTier
{
    [JsonPropertyName("input")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Input { get; init; }

    [JsonPropertyName("output")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Output { get; init; }

    [JsonPropertyName("cacheRead")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? CacheRead { get; init; }

    [JsonPropertyName("cacheWrite")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? CacheWrite { get; init; }

    [JsonPropertyName("imageInput")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? ImageInput { get; init; }

    [JsonPropertyName("imageOutput")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? ImageOutput { get; init; }

    [JsonPropertyName("maxPromptTokens")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? MaxPromptTokens { get; init; }
}
