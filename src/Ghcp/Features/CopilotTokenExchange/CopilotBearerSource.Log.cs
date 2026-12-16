namespace Ghcp.Features.CopilotTokenExchange;

public sealed partial class CopilotBearerSource
{
    [LoggerMessage(EventId = 3201, Level = LogLevel.Warning, Message = "Copilot token refresh attempt {Attempt} failed ({Reason}); retrying in {DelaySeconds}s.")]
    private static partial void LogRefreshRetry(ILogger logger, int attempt, string reason, int delaySeconds);

    [LoggerMessage(EventId = 3202, Level = LogLevel.Warning, Message = "Scheduled Copilot token refresh failed ({Reason}); keeping previous credential and retrying in {DelaySeconds}s.")]
    private static partial void LogScheduledRefreshFailed(ILogger logger, string reason, int delaySeconds);

    [LoggerMessage(EventId = 3203, Level = LogLevel.Debug, Message = "Copilot token refreshed; next scheduled refresh in {DelaySeconds}s.")]
    private static partial void LogRefreshSucceeded(ILogger logger, int delaySeconds);

    [LoggerMessage(EventId = 3204, Level = LogLevel.Warning, Message = "On-demand Copilot token refresh failed ({Reason}).")]
    private static partial void LogOnDemandRefreshFailed(ILogger logger, string reason);

    [LoggerMessage(EventId = 3205, Level = LogLevel.Warning, Message = "Copilot token lease field clamped: {Detail}.")]
    private static partial void LogLeaseFieldClamped(ILogger logger, string detail);
}
