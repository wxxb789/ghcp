namespace Ghcp.Features.GitHubDeviceFlow;

public sealed partial class GitHubDeviceFlowClient
{
    [LoggerMessage(EventId = 3101, Level = LogLevel.Debug, Message = "GitHub device authorization created; expires in {ExpiresInSeconds}s, interval {IntervalSeconds}s.")]
    private static partial void LogDeviceCodeCreated(ILogger logger, int expiresInSeconds, int intervalSeconds);

    [LoggerMessage(EventId = 3102, Level = LogLevel.Debug, Message = "GitHub device authorization poll returned {ErrorCode}; retrying in {DelaySeconds}s.")]
    private static partial void LogPollContinuing(ILogger logger, string errorCode, int delaySeconds);

    [LoggerMessage(EventId = 3103, Level = LogLevel.Warning, Message = "GitHub device authorization poll failed with HTTP {StatusCode}; retrying in {DelaySeconds}s.")]
    private static partial void LogPollTransientHttp(ILogger logger, int statusCode, int delaySeconds);

    [LoggerMessage(EventId = 3104, Level = LogLevel.Warning, Message = "GitHub device authorization poll transport error ({Reason}); retrying in {DelaySeconds}s.")]
    private static partial void LogPollTransientTransport(ILogger logger, string reason, int delaySeconds);

    [LoggerMessage(EventId = 3105, Level = LogLevel.Debug, Message = "GitHub identity verified for login {Login}.")]
    private static partial void LogIdentityVerified(ILogger logger, string login);
}
