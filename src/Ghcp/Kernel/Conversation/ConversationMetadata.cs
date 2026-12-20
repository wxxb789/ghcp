namespace Ghcp.Kernel.Conversation;

public sealed record ConversationMetadata
{
    public ConversationText? User { get; init; }

    public ConversationText? ServiceTier { get; init; }

    public ConversationJson? Raw { get; init; }

    public ConversationJson? ContextManagement { get; init; }

    public string[] Betas { get; init; } = [];
}
