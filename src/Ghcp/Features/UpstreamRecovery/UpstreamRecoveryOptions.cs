namespace Ghcp.Features.UpstreamRecovery;

public sealed class UpstreamRecoveryOptions(
    int maxRetries = 1,
    TimeSpan? recoveryBudget = null,
    TimeSpan? baseDelay = null,
    TimeSpan? maxDelay = null,
    Func<double>? jitter = null)
{
    public int MaxRetries { get; } = Math.Clamp(maxRetries, 0, 2);

    public TimeSpan RecoveryBudget { get; } = Milliseconds(recoveryBudget, 60_000, 1_000, 120_000);

    public TimeSpan BaseDelay { get; } = Milliseconds(baseDelay, 2_000, 0);

    public TimeSpan MaxDelay { get; } = Milliseconds(maxDelay, 60_000, 1);

    public Func<double> Jitter { get; } = jitter ?? Random.Shared.NextDouble;

    private static TimeSpan Milliseconds(TimeSpan? value, long fallback, long min, long max = long.MaxValue) =>
        TimeSpan.FromMilliseconds(Math.Clamp(value?.Ticks / TimeSpan.TicksPerMillisecond ?? fallback, min, max));
}
