using System.Text.Json.Serialization;

namespace Ghcp.Features.ModelCatalog;

public sealed class CopilotModelCapabilities
{
    [JsonPropertyName("supports")]
    public CopilotModelSupports? Supports { get; set; }

    [JsonPropertyName("limits")]
    public CopilotModelLimits? Limits { get; set; }
}
