namespace Ghcp.Kernel.Conversation;

public enum ConversationStopReason
{
    None,
    Unmapped,
    EndTurn,
    MaxTokens,
    StopSequence,
    ToolUse,
    ContentFilter,
    Refusal,
    PauseTurn,
    Incomplete,
    Failed,
}
