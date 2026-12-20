namespace Ghcp.Features.RequestGuard;

public sealed partial class RequestRateLimiter
{
    [LoggerMessage(EventId = 3611, Level = LogLevel.Warning, Message = "Rate limit exceeded. Need to wait {Seconds} more seconds.")]
    private static partial void WarnRateLimitExceeded(ILogger logger, long seconds);

    [LoggerMessage(EventId = 3612, Level = LogLevel.Warning, Message = "Rate limit reached. Waiting {Seconds} seconds before proceeding...")]
    private static partial void WarnRateLimitWait(ILogger logger, long seconds);

    [LoggerMessage(EventId = 3613, Level = LogLevel.Debug, Message = "Rate limit wait completed, proceeding with request")]
    private static partial void DebugRateLimitWaitCompleted(ILogger logger);
}
