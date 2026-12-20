namespace Ghcp.Kernel.Conversation;

/// <summary>Null values are unknown, not estimates of zero.</summary>
public readonly record struct ConversationTokenUsage(
    double? InputTokens = null,
    double? OutputTokens = null,
    double? CacheReadInputTokens = null,
    double? CacheCreationInputTokens = null,
    double? ReasoningTokens = null,
    double? TotalTokens = null);
