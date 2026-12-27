using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ghcp.Features.ModelCatalog;

/// <summary>
/// One catalog entry (ghc-proxy types/copilot.ts:200-265). `vendor`/`name` stay raw so a missing field
/// can be omitted and an explicit null preserved by the /models projection.
/// </summary>
public sealed class CopilotModel
{
    [JsonPropertyName("id")]
    public JsonElement Id { get; set; }

    [JsonPropertyName("vendor")]
    public JsonElement Vendor { get; set; }

    [JsonPropertyName("name")]
    public JsonElement Name { get; set; }

    [JsonPropertyName("version")]
    public JsonElement Version { get; set; }

    [JsonPropertyName("preview")]
    public JsonElement Preview { get; set; }

    [JsonPropertyName("model_picker_enabled")]
    public JsonElement PickerEnabled { get; set; }

    [JsonPropertyName("supported_endpoints")]
    public List<string>? SupportedEndpoints { get; set; }

    [JsonPropertyName("capabilities")]
    public CopilotModelCapabilities? Capabilities { get; set; }

    [JsonPropertyName("policy")]
    public CopilotModelPolicy? Policy { get; set; }

    [JsonPropertyName("billing")]
    public CopilotModelBilling? Billing { get; set; }
}
