namespace Ghcp.Features.GenerativePipeline;

/// <summary>The passthrough-patched result handed to the caller: rewritten request, upstream headers and effects.</summary>
public sealed class PatchOutcome
{
    public PatchOutcome(
        ReadOnlyMemory<byte> requestBody,
        IReadOnlyDictionary<string, string> headers,
        IReadOnlyList<string> effects)
    {
        RequestBody = requestBody;
        Headers = headers;
        Effects = effects;
    }

    public ReadOnlyMemory<byte> RequestBody { get; }

    public IReadOnlyDictionary<string, string> Headers { get; }

    public IReadOnlyList<string> Effects { get; }
}
