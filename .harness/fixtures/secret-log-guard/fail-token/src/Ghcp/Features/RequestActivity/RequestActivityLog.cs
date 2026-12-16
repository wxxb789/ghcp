using Microsoft.Extensions.Logging;

namespace Ghcp.Features.RequestActivity;

public static partial class RequestActivityLog
{
    [LoggerMessage(EventId = 2, Level = LogLevel.Debug, Message = "Upstream token {token} was accepted")]
    public static partial void TokenAccepted(ILogger logger, string token);
}
