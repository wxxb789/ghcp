using System.Text.Json;

namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>
/// A Responses document whose JSON parsed but whose declared shape is not the protocol's: a missing
/// envelope, a JSON `null` frame, a non-numeric non-`null` count, an `output` that is not an array.
/// The stream decoder turns it into
/// the pinned shape-failure frame instead of aborting the response.
/// </summary>
internal sealed class ResponsesShapeException(string message) : JsonException(message)
{
    public static ResponsesShapeException Unexpected() => new("Unexpected Responses document shape.");
}
