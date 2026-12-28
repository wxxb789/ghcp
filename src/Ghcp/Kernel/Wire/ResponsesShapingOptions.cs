namespace Ghcp.Kernel.Wire;

/// <summary>Resolved Responses shaping switches passed from composition into the pipeline slices.</summary>
public sealed record ResponsesShapingOptions(
    bool UseFunctionApplyPatch,
    bool ResponsesChatCompletionsFallback = false,
    bool CrossWireReach = true,
    bool ResponsesOfficialEmulator = false);
