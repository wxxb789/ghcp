using System.Text.Json.Serialization;

namespace Ghcp.Features.RequestActivity;

public sealed record ObservedEffect(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("count")] int Count);
