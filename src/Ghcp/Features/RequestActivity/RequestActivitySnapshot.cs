using System.Text.Json.Serialization;

namespace Ghcp.Features.RequestActivity;

public sealed record RequestActivitySnapshot(
    [property: JsonPropertyName("active")] IReadOnlyList<ObservedRequest> Active,
    [property: JsonPropertyName("recent")] IReadOnlyList<ObservedRequest> Recent,
    [property: JsonPropertyName("totals")] RequestActivityTotals Totals,
    [property: JsonPropertyName("effectCounts")] IReadOnlyDictionary<string, int> EffectCounts);
