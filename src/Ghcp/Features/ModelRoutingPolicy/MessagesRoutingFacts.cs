namespace Ghcp.Features.ModelRoutingPolicy;

/// <summary>The Messages request facts the compact small-model policy inspects.</summary>
public sealed record MessagesRoutingFacts(
    bool CompactSystemPromptStart,
    bool HasTools,
    bool HasThinking,
    bool HasVision,
    bool BetaExtendsContext);
