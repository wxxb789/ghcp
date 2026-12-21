namespace Ghcp.Kernel.Conversation;

public sealed record ConversationToolChoice(
    ConversationToolChoiceKind Kind, ConversationText? Name = null, bool? ParallelToolCalls = null);
