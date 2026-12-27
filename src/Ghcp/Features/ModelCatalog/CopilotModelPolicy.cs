using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ghcp.Features.ModelCatalog;

public sealed class CopilotModelPolicy
{
    [JsonPropertyName("state")]
    public JsonElement State { get; set; }

    [JsonPropertyName("terms")]
    public JsonElement Terms { get; set; }
}
