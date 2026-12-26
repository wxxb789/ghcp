namespace Ghcp.Features.CopilotMessagesWire;

/// <summary>One encoded IR -&gt; Messages request: clean JSON body, headers and counted losses.</summary>
public sealed record CopilotMessagesEncodedRequest(
    ReadOnlyMemory<byte> Body,
    IReadOnlyDictionary<string, string> Headers,
    IReadOnlyList<string> Effects);
