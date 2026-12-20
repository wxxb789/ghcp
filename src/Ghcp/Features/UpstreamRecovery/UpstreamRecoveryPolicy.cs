namespace Ghcp.Features.UpstreamRecovery;

internal static class UpstreamRecoveryPolicy
{
    internal static bool IsCapacity(int status) => status is 429 or 529;

    internal static bool IsTransient(int status) => IsCapacity(status) || status is 408 or 500 or 502 or 503 or 504;

    internal static long BackoffMilliseconds(UpstreamRecoveryOptions options, int retryCount, double remainingMilliseconds)
    {
        double cap = Math.Min(
            Math.Min(Math.ScaleB(options.BaseDelay.TotalMilliseconds, retryCount), options.MaxDelay.TotalMilliseconds),
            Math.Max(0, remainingMilliseconds));
        double sample = options.Jitter();
        return sample > 0 ? (long)Math.Floor(cap * Math.Min(sample, 1)) : 0;
    }
}
