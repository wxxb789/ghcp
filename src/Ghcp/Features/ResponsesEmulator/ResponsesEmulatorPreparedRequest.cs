using System.Text.Json.Nodes;
using Ghcp.Features.OpenAiResponsesProtocol;

namespace Ghcp.Features.ResponsesEmulator;

/// <summary>The expanded upstream payload and captured decoration inputs for one emulator create.</summary>
public sealed class ResponsesEmulatorPreparedRequest
{
    public required JsonObject UpstreamPayload { get; init; }

    public required JsonObject Conversation { get; init; }

    public string? PreviousResponseId { get; init; }

    public required bool ShouldStore { get; init; }

    public required ResponsesResponseDecoration Decoration { get; init; }

    public required JsonArray ExpandedInput { get; init; }
}
