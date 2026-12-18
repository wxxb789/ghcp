using System.Text.Json.Serialization;

namespace Ghcp.Features.ModelCatalog;

public sealed class CopilotModelCapabilities
{
    [JsonPropertyName("limits")]
    public CopilotModelLimits? Limits { get; set; }
}
