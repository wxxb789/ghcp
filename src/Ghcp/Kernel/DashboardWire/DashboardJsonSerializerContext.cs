using System.Text.Json.Serialization;

namespace Ghcp.Kernel.DashboardWire;

[JsonSerializable(typeof(DashboardEnvelope))]
[JsonSerializable(typeof(DashboardErrorBody))]
[JsonSerializable(typeof(DashboardError))]
public sealed partial class DashboardJsonSerializerContext : JsonSerializerContext
{
}
