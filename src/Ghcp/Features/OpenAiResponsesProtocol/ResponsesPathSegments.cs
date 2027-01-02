using System.Runtime.CompilerServices;

namespace Ghcp.Features.OpenAiResponsesProtocol;

/// <summary>The schema's deepest path has six segments (input[i].output[j].prompt_cache_breakpoint.mode).</summary>
[InlineArray(8)]
internal struct ResponsesPathSegments
{
    private ResponsesPathSegment _first;
}
