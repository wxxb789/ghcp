using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ghcp.Features.ModelCatalog;

public sealed class CopilotModelCapabilities
{
    [JsonPropertyName("family")]
    public JsonElement Family { get; set; }

    [JsonPropertyName("object")]
    public JsonElement CapabilityObject { get; set; }

    [JsonPropertyName("type")]
    public JsonElement CapabilityType { get; set; }

    [JsonPropertyName("supports")]
    public CopilotModelSupports? Supports { get; set; }

    [JsonPropertyName("limits")]
    public CopilotModelLimits? Limits { get; set; }

    /// <summary>
    /// The BPE encoding the model counts with (`capabilities.tokenizer`, `o200k_base`/`cl100k_base`).
    /// Raw because the catalog is untrusted: only a string names an encoding, and a missing field means
    /// ghc-proxy's `o200k_base` default.
    /// </summary>
    [JsonPropertyName("tokenizer")]
    public JsonElement Tokenizer { get; set; }

    /// <summary>The advertised encoding name, or null when the field is absent or not a string.</summary>
    public string? TokenizerName =>
        Tokenizer.ValueKind == JsonValueKind.String ? Tokenizer.GetString() : null;
}
