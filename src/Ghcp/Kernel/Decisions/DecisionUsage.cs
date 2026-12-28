namespace Ghcp.Kernel.Decisions;

/// <summary>Decisions token usage with detail counts defaulted by the response mapper.</summary>
public sealed class DecisionUsage
{
    public DecisionUsage(
        long inputTokens,
        long outputTokens,
        long cachedTokens = 0,
        long cacheWriteTokens = 0,
        long reasoningTokens = 0)
    {
        InputTokens = inputTokens;
        OutputTokens = outputTokens;
        CachedTokens = cachedTokens;
        CacheWriteTokens = cacheWriteTokens;
        ReasoningTokens = reasoningTokens;
    }

    public long InputTokens { get; }

    public long OutputTokens { get; }

    public long CachedTokens { get; }

    public long CacheWriteTokens { get; }

    public long ReasoningTokens { get; }

    public long TotalTokens => InputTokens + OutputTokens;
}
