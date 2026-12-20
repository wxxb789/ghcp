namespace Ghcp.Kernel.Conversation;

public readonly record struct ConversationStreaming(bool? Stream, bool IncludeUsage = false);
