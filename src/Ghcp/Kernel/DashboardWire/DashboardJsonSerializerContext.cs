using System.Text.Json.Serialization;

namespace Ghcp.Kernel.DashboardWire;

/// <summary>
/// Shared source-generated STJ context for the Kernel dashboard wire DTOs. Monitor slices use their
/// own response contexts; this shared context is the contract-named extension point for 0016b/0016c
/// shared DTO serialization (no reflection, NativeAOT-safe).
/// </summary>
[JsonSerializable(typeof(DashboardEnvelope))]
[JsonSerializable(typeof(DashboardErrorBody))]
[JsonSerializable(typeof(DashboardError))]
public sealed partial class DashboardJsonSerializerContext : JsonSerializerContext
{
}
