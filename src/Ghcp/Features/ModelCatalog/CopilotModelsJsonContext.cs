using System.Text.Json.Serialization;

namespace Ghcp.Features.ModelCatalog;

[JsonSerializable(typeof(CopilotModelsResponse))]
internal sealed partial class CopilotModelsJsonContext : JsonSerializerContext
{
}
