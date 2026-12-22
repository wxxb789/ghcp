namespace Ghcp.Kernel.Conversation;

public sealed record ConversationTurn(ConversationRole Role, ConversationPart[] Parts);
