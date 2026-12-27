namespace Ghcp.Features.UpstreamRecovery;

/// <summary>Structured recovery event consumed by the console recovery summary log.</summary>
public sealed record RecoveryEvent
{
    public required string RequestId { get; init; }

    public string? AccountName { get; init; }

    public string? CallerRequestId { get; init; }

    public required string Event { get; init; }

    public int? RetryCount { get; init; }

    public int? Status { get; init; }

    public string? ConnectionClass { get; init; }

    public string? EffectiveModel { get; init; }

    public string? Scope { get; init; }

    public int? ActiveSlots { get; init; }

    public int? MaxSlots { get; init; }

    public int? PendingDepth { get; init; }

    public int? MaxPendingDepth { get; init; }

    public long? QueueWaitMs { get; init; }

    public string? DelaySource { get; init; }

    public long? DelayMs { get; init; }

    public long? ElapsedMs { get; init; }

    public long? RemainingBudgetMs { get; init; }

    public string? Decision { get; init; }
}
