using Microsoft.Extensions.Logging;

namespace Ghcp.Features.RequestActivity;

public static partial class RequestActivityLog
{
    [LoggerMessage(EventId = 3, Level = LogLevel.Debug, Message = "HTTP status {HTTPStatus}")]
    public static partial void Status(ILogger logger, int HTTPStatus);
}
