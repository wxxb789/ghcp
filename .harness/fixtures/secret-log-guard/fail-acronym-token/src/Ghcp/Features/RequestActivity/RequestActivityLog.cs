using Microsoft.Extensions.Logging;

namespace Ghcp.Features.RequestActivity;

public static partial class RequestActivityLog
{
    [LoggerMessage(EventId = 4, Level = LogLevel.Debug, Message = "JWT token {JWTToken}")]
    public static partial void TokenSeen(ILogger logger, string JWTToken);
}
