namespace Ghcp.Kernel.Wire;

/// <summary>Resolved Responses shaping switch passed from composition into the pipeline slices.</summary>
public sealed record ResponsesShapingOptions(bool UseFunctionApplyPatch);
