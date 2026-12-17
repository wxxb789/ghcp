using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.OpenAiChatProtocol;

public sealed class OpenAiChatRequestFacts
{
    public required JsonRewriteNode Root { get; init; }

    public required string Model { get; init; }

    public required RequestFacts GenericFacts { get; init; }

    public required bool HasMarker { get; init; }

    public SubagentMarkerPayload? Marker { get; init; }

    public required bool HasImage { get; init; }

    public required bool HasAssistantOrTool { get; init; }

    public required bool HadBom { get; init; }

    public int? FirstSystemOrDeveloperIndex { get; init; }

    public int? LastNonUserIndex { get; init; }

    public int? LastToolIndex { get; init; }
}
