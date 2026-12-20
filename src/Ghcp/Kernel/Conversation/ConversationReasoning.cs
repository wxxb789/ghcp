namespace Ghcp.Kernel.Conversation;

public sealed record ConversationReasoning(
    ConversationReasoningMode Mode = ConversationReasoningMode.Unspecified,
    double? BudgetTokens = null,
    ConversationText? Effort = null);
