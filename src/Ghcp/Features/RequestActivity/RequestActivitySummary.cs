using System.Text.Json.Serialization;

namespace Ghcp.Features.RequestActivity;

public sealed record RequestActivitySummary(
    [property: JsonPropertyName("active")] int Active,
    [property: JsonPropertyName("recent")] int Recent,
    [property: JsonPropertyName("totals")] RequestActivityTotals Totals,
    [property: JsonPropertyName("effectCounts")] IReadOnlyDictionary<string, int> EffectCounts);
