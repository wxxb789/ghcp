using Ghcp.Kernel.Wire;
using SelectedWire = Ghcp.Features.WireSelection.WireSelection;

namespace Ghcp.Features.GenerativePipeline;

/// <summary>The wire selection, upstream headers, and effects; no data borrowed from the request lease escapes.</summary>
public sealed record PatchOutcome(
    IReadOnlyDictionary<string, string> Headers,
    IReadOnlyList<string> Effects,
    SelectedWire Selection)
{
    public PatchTerminal Terminal { get; init; }

    public OverloadFallback? OverloadFallback { get; init; }

    public IReadOnlyList<ModelTraceStep> ModelTrace { get; init; } = Array.Empty<ModelTraceStep>();
}
