using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Kernel.Conversation;

/// <summary>An event with a typed case. Frame-backed text and JSON may only be read during the callback.</summary>
public readonly struct ConversationStreamEvent
{
    private readonly ConversationText? _firstText;
    private readonly ConversationText? _secondText;

    private ConversationStreamEvent(
        ConversationStreamEventKind kind,
        int index = 0,
        ConversationStreamPartKind partKind = default,
        ConversationText? firstText = null,
        ConversationText? secondText = null,
        ConversationJson raw = default,
        ConversationStopReason stopReason = default,
        ConversationTokenUsage? usage = null,
        ProxyError? error = null,
        long? created = null)
    {
        Kind = kind;
        Index = index;
        PartKind = partKind;
        _firstText = firstText;
        _secondText = secondText;
        Raw = raw;
        StopReason = stopReason;
        Usage = usage;
        Error = error;
        Created = created;
    }

    public ConversationStreamEventKind Kind { get; }

    public int Index { get; }

    public ConversationStreamPartKind PartKind { get; }

    public ConversationText? Id => Kind == ConversationStreamEventKind.ResponseStarted ? _firstText : null;

    public ConversationText? Model => Kind == ConversationStreamEventKind.ResponseStarted ? _secondText : null;

    public ConversationText? CallId => Kind == ConversationStreamEventKind.PartStarted ? _firstText : null;

    public ConversationText? Name => Kind == ConversationStreamEventKind.PartStarted ? _secondText : null;

    public ConversationText? StopSequence => Kind == ConversationStreamEventKind.ResponseCompleted ? _firstText : null;

    public ConversationText? Signature => Kind == ConversationStreamEventKind.SignatureDelta ? _firstText : null;

    public ConversationText RefusalText =>
        Kind == ConversationStreamEventKind.RefusalDelta ? _firstText.GetValueOrDefault() : default;

    public ConversationText Phase =>
        Kind == ConversationStreamEventKind.PhaseChanged ? _firstText.GetValueOrDefault() : default;

    public ConversationText Text => Kind is ConversationStreamEventKind.TextDelta or ConversationStreamEventKind.ReasoningDelta
        or ConversationStreamEventKind.ToolArgumentsDelta ? _firstText.GetValueOrDefault() : default;

    public ConversationJson Raw { get; }

    public ConversationStopReason StopReason { get; }

    public ConversationTokenUsage? Usage { get; }

    public ProxyError? Error { get; }

    public long? Created { get; }

    public readonly record struct ResponseStartedEvent(ConversationText Id, ConversationText Model, ConversationTokenUsage? Usage = null)
    {
        public long? Created { get; init; }
    }

    public readonly record struct PartStartedEvent(
        int Index, ConversationStreamPartKind Kind, ConversationText? CallId = null, ConversationText? Name = null);

    public readonly record struct TextDeltaEvent(int Index, ConversationText Text);

    public readonly record struct ReasoningDeltaEvent(int Index, ConversationText Text);

    public readonly record struct SignatureDeltaEvent(int Index, ConversationText Signature);

    public readonly record struct RefusalDeltaEvent(int Index, ConversationText Text);

    public readonly record struct PhaseChangedEvent(ConversationText Phase);

    public readonly record struct ToolArgumentsDeltaEvent(int Index, ConversationText Text);

    public readonly record struct CitationAddedEvent(int Index, ConversationJson Raw);

    public readonly record struct PartCompletedEvent(int Index);

    public readonly record struct UsageUpdatedEvent(ConversationTokenUsage Usage);

    public readonly record struct ResponseCompletedEvent(
        ConversationStopReason StopReason, ConversationTokenUsage? Usage = null, ConversationText? StopSequence = null);

    public readonly record struct StreamFailedEvent(ProxyError Error);

    public readonly record struct KeepAliveEvent;

    public static implicit operator ConversationStreamEvent(ResponseStartedEvent value) =>
        new(ConversationStreamEventKind.ResponseStarted, firstText: value.Id, secondText: value.Model, usage: value.Usage, created: value.Created);

    public static implicit operator ConversationStreamEvent(PartStartedEvent value) =>
        new(ConversationStreamEventKind.PartStarted, value.Index, value.Kind, firstText: value.CallId, secondText: value.Name);

    public static implicit operator ConversationStreamEvent(TextDeltaEvent value) =>
        new(ConversationStreamEventKind.TextDelta, value.Index, firstText: value.Text);

    public static implicit operator ConversationStreamEvent(ReasoningDeltaEvent value) =>
        new(ConversationStreamEventKind.ReasoningDelta, value.Index, firstText: value.Text);

    public static implicit operator ConversationStreamEvent(SignatureDeltaEvent value) =>
        new(ConversationStreamEventKind.SignatureDelta, value.Index, firstText: value.Signature);

    public static implicit operator ConversationStreamEvent(RefusalDeltaEvent value) =>
        new(ConversationStreamEventKind.RefusalDelta, value.Index, firstText: value.Text);

    public static implicit operator ConversationStreamEvent(PhaseChangedEvent value) =>
        new(ConversationStreamEventKind.PhaseChanged, firstText: value.Phase);

    public static implicit operator ConversationStreamEvent(ToolArgumentsDeltaEvent value) =>
        new(ConversationStreamEventKind.ToolArgumentsDelta, value.Index, firstText: value.Text);

    public static implicit operator ConversationStreamEvent(CitationAddedEvent value) =>
        new(ConversationStreamEventKind.CitationAdded, value.Index, raw: value.Raw);

    public static implicit operator ConversationStreamEvent(PartCompletedEvent value) =>
        new(ConversationStreamEventKind.PartCompleted, value.Index);

    public static implicit operator ConversationStreamEvent(UsageUpdatedEvent value) =>
        new(ConversationStreamEventKind.UsageUpdated, usage: value.Usage);

    public static implicit operator ConversationStreamEvent(ResponseCompletedEvent value) =>
        new(ConversationStreamEventKind.ResponseCompleted, firstText: value.StopSequence, stopReason: value.StopReason, usage: value.Usage);

    public static implicit operator ConversationStreamEvent(StreamFailedEvent value) =>
        new(ConversationStreamEventKind.StreamFailed, error: value.Error);

    public static implicit operator ConversationStreamEvent(KeepAliveEvent value) => new(ConversationStreamEventKind.KeepAlive);
}
