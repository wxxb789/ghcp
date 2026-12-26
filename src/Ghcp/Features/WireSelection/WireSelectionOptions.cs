namespace Ghcp.Features.WireSelection;

/// <summary>Selection switches resolved from configuration; the default is the pre-0010a ladder.</summary>
public readonly record struct WireSelectionOptions(bool ResponsesChatCompletionsFallback = false);
