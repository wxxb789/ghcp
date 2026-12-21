using Ghcp.Kernel.Wire;

namespace Ghcp.Features.GenerativePipeline;

/// <summary>The passthrough-patched result handed to the caller: rewritten request, upstream headers and effects.</summary>
public sealed class PatchOutcome
{
    public PatchOutcome(
        ReadOnlyMemory<byte> requestBody,
        IReadOnlyDictionary<string, string> headers,
        IReadOnlyList<string> effects,
        PassthroughDecision decision = default)
    {
        RequestBody = requestBody;
        Headers = headers;
        Effects = effects;
        Decision = decision;
    }

    public ReadOnlyMemory<byte> RequestBody { get; }

    public IReadOnlyDictionary<string, string> Headers { get; }

    public IReadOnlyList<string> Effects { get; }

    public PassthroughDecision Decision { get; }

    public PatchTerminal Terminal { get; init; }
}
