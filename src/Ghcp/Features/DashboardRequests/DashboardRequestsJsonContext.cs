using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardRequests;

[JsonSerializable(typeof(RequestsResponse))]
internal sealed partial class DashboardRequestsJsonContext : JsonSerializerContext
{
}
