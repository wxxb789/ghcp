namespace Ghcp.Features.OpenAiResponsesProtocol;

/// <summary>One alias in the bridge tool map: the canonical Responses identity behind the Chat name.</summary>
public sealed record OpenAiResponsesBridgeTool(
    OpenAiResponsesBridgeToolKind Kind,
    string Name,
    string? Namespace);
