namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>
/// One encoded Messages -&gt; Responses request: the upstream body, the counted losses and the facts
/// <see cref="CopilotResponsesPatchPlan.BuildTranslated"/> needs.
/// </summary>
public sealed record CopilotResponsesEncodedRequest(
    ReadOnlyMemory<byte> Body,
    IReadOnlyList<string> Effects,
    CopilotResponsesTranslatedFacts Facts);
