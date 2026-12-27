using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ghcp.Features.M365Target;

internal sealed class M365CatalogPayload
{
    [JsonPropertyName("data")]
    public List<M365CatalogEntry?>? Data { get; set; }
}
