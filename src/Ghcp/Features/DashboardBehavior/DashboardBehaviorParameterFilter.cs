using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardBehavior;

public sealed record DashboardBehaviorParameterFilter(
    [property: JsonPropertyName("models")] IReadOnlyList<string> Models,
    [property: JsonPropertyName("params")] IReadOnlyList<string> Params);
