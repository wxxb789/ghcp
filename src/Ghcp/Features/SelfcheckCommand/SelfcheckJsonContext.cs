using System.Text.Json.Serialization;

namespace Ghcp.Features.SelfcheckCommand;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(SelfcheckResult))]
public sealed partial class SelfcheckJsonContext : JsonSerializerContext
{
}
