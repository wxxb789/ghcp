namespace Ghcp.Features.WireSelection;

/// <summary>
/// Selection switches resolved from configuration. The member is inverted on purpose: record-struct
/// <c>default(T)</c> zeroes every field, so <see cref="DisableCrossWireReach"/> false makes every
/// three-argument <c>Select</c> run with the production cross-wire reach on.
/// </summary>
public readonly record struct WireSelectionOptions(
    bool ResponsesChatCompletionsFallback = false,
    bool DisableCrossWireReach = false,
    bool ResponsesEmulator = false);
