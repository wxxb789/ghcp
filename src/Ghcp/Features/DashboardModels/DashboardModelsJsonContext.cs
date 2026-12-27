using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardModels;

[JsonSerializable(typeof(DashboardModelsResponse))]
[JsonSerializable(typeof(DashboardModel))]
internal sealed partial class DashboardModelsJsonContext : JsonSerializerContext
{
}
