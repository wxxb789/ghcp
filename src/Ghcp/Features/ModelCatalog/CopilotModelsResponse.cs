using System.Text.Json.Serialization;

namespace Ghcp.Features.ModelCatalog;

public sealed class CopilotModelsResponse
{
    [JsonPropertyName("data")]
    public List<CopilotModel>? Data { get; set; }
}
