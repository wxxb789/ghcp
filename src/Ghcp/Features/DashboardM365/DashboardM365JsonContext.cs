using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardM365;

[JsonSerializable(typeof(DashboardM365Response))]
[JsonSerializable(typeof(DashboardM365ProbeResponse))]
[JsonSerializable(typeof(DashboardM365SignInResponse))]
internal sealed partial class DashboardM365JsonContext : JsonSerializerContext
{
}
