using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardModels;

public sealed class DashboardModelCapabilities
{
    [JsonPropertyName("family")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Family { get; init; }

    [JsonPropertyName("object")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? CapabilityObject { get; init; }

    [JsonPropertyName("tokenizer")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Tokenizer { get; init; }

    [JsonPropertyName("type")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? CapabilityType { get; init; }

    [JsonPropertyName("limits")]
    public required DashboardModelLimits Limits { get; init; }

    [JsonPropertyName("supports")]
    public required DashboardModelSupports Supports { get; init; }
}
