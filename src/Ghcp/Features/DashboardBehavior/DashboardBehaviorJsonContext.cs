using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardBehavior;

[JsonSerializable(typeof(BehaviorResponse))]
internal sealed partial class DashboardBehaviorJsonContext : JsonSerializerContext
{
}
