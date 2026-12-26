namespace Ghcp.Kernel.Conversation;

public sealed record ConversationResponse(
    ConversationText Id,
    ConversationText ServedModel,
    ConversationPart[] Output,
    ConversationStopReason StopReason,
    ConversationTokenUsage Usage)
{
    public ConversationText? StopSequence { get; init; }

    public long? Created { get; init; }

    public ConversationText? ServiceTier { get; init; }

    public ConversationText? Phase { get; init; }
}
