using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ghcp.Features.M365Target;

internal sealed class M365CatalogEntry
{
    [JsonPropertyName("id")]
    public JsonElement Id { get; set; }

    [JsonPropertyName("name")]
    public JsonElement Name { get; set; }

    [JsonPropertyName("publisher")]
    public JsonElement Publisher { get; set; }

    [JsonPropertyName("supported_endpoints")]
    public JsonElement SupportedEndpoints { get; set; }

    [JsonPropertyName("capabilities")]
    public JsonElement Capabilities { get; set; }
}
