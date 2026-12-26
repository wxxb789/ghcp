namespace Ghcp.Kernel.Conversation;

public enum ConversationStreamEventKind
{
    Unknown,
    ResponseStarted,
    PartStarted,
    TextDelta,
    ReasoningDelta,
    ToolArgumentsDelta,
    CitationAdded,
    PartCompleted,
    UsageUpdated,
    ResponseCompleted,
    StreamFailed,
    KeepAlive,
    SignatureDelta,
    RefusalDelta,
    PhaseChanged,
}
