using System.Text.Json.Serialization;

namespace Ghcp.Features.RequestActivity;

public sealed record ObservedModelTransform(
    [property: JsonPropertyName("tag")] string Tag,
    [property: JsonPropertyName("from")] string From,
    [property: JsonPropertyName("to")] string To);
