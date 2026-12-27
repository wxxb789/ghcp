using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardOverview;

[JsonSerializable(typeof(DashboardOverviewResponse))]
[JsonSerializable(typeof(DashboardQuota))]
internal sealed partial class DashboardOverviewJsonContext : JsonSerializerContext
{
}
