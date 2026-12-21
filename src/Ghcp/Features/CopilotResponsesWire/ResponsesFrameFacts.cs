namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>
/// Single-span frame facts shared by <see cref="ResponsesStreamIdentityPatch"/> and
/// <see cref="ResponsesTerminalObserver"/>. Duplicate JSON keys use last-key-wins semantics like
/// JavaScript <c>JSON.parse</c>. Value spans are offsets into the original frame data.
/// </summary>
internal readonly struct ResponsesFrameFacts
{
    public bool IsValidObject { get; init; }

    public string? Type { get; init; }

    public string? ResponseId { get; init; }

    public int ResponseIdStart { get; init; }

    public int ResponseIdEnd { get; init; }

    public bool ResponseIsObject { get; init; }

    public string? ResponseStatus { get; init; }

    public bool ResponseErrorTruthy { get; init; }

    public double? OutputIndex { get; init; }

    public string? ItemId { get; init; }

    public int ItemIdStart { get; init; }

    public int ItemIdEnd { get; init; }

    public string? OutputItemId { get; init; }

    public int OutputItemIdStart { get; init; }

    public int OutputItemIdEnd { get; init; }
}
