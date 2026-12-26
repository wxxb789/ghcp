namespace Ghcp.Features.OpenAiResponsesProtocol;

/// <summary>A declared tool_choice reference kept for the response-side choice validation.</summary>
public sealed record OpenAiResponsesBridgeToolReference(string Type, string Name, string? Namespace);
