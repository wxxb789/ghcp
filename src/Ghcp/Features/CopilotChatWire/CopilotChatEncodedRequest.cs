namespace Ghcp.Features.CopilotChatWire;

public sealed record CopilotChatEncodedRequest(
    ReadOnlyMemory<byte> Body,
    IReadOnlyDictionary<string, string> Headers,
    IReadOnlyList<string> Effects);
