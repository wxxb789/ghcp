using Microsoft.Extensions.Logging;

namespace Ghcp.Features.RequestActivity;

public static partial class RequestActivityLog
{
    [LoggerMessage(EventId = 3, Level = LogLevel.Debug, Message = "Dropped response body {body}")]
    public static partial void BodyDropped(ILogger logger, string body);
}
