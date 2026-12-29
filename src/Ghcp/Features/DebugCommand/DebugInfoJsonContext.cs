using System.Text.Json.Serialization;

namespace Ghcp.Features.DebugCommand;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(DebugInfo))]
public sealed partial class DebugInfoJsonContext : JsonSerializerContext
{
}
