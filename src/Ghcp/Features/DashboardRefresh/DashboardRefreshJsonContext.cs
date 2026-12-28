using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardRefresh;

[JsonSerializable(typeof(MetadataRefreshResponse))]
[JsonSerializable(typeof(DashboardMetadataRefreshResult))]
[JsonSerializable(typeof(DashboardMetadataRefreshAccount))]
internal sealed partial class DashboardRefreshJsonContext : JsonSerializerContext
{
}
