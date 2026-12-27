using System.Text.Json.Serialization;

namespace Ghcp.Features.RequestActivity;

public sealed record RequestActivityTotals(
    [property: JsonPropertyName("started")] int Started,
    [property: JsonPropertyName("completed")] int Completed,
    [property: JsonPropertyName("failed")] int Failed,
    [property: JsonPropertyName("aborted")] int Aborted);
