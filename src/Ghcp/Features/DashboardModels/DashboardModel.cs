using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardModels;

public sealed class DashboardModel
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Name { get; init; }

    [JsonPropertyName("vendor")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Vendor { get; init; }

    [JsonPropertyName("version")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Version { get; init; }

    [JsonPropertyName("preview")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Preview { get; init; }

    [JsonPropertyName("pickerEnabled")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? PickerEnabled { get; init; }

    [JsonPropertyName("upstream")]
    public required DashboardModelUpstream Upstream { get; init; }

    [JsonPropertyName("effective")]
    public required DashboardModelEffective Effective { get; init; }
}
