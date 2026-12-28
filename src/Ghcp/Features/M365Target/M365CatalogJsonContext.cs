using System.Text.Json.Serialization;

namespace Ghcp.Features.M365Target;

[JsonSerializable(typeof(M365CatalogPayload))]
internal sealed partial class M365CatalogJsonContext : JsonSerializerContext
{
}
