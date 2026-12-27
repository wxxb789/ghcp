using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardModels;

public sealed class DashboardModelPolicy
{
    [JsonPropertyName("state")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? State { get; init; }

    [JsonPropertyName("terms")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Terms { get; init; }
}
