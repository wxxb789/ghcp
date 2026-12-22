namespace Ghcp.Kernel.Conversation;

/// <summary>Null values are unknown, not estimates of zero.</summary>
public readonly record struct ConversationTokenUsage(
    double? InputTokens = null,
    double? OutputTokens = null,
    double? CacheReadInputTokens = null,
    double? CacheCreationInputTokens = null,
    double? ReasoningTokens = null,
    double? TotalTokens = null)
{
    /// <summary>Whether the wire reported a cache-read field, distinguishing an explicit null from absence.</summary>
    public bool CacheReadInputTokensPresent { get; init; }
}
