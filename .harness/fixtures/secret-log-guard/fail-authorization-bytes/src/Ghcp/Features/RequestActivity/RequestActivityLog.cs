using Microsoft.Extensions.Logging;

namespace Ghcp.Features.RequestActivity;

public static partial class RequestActivityLog
{
    // A credential in bytes; the size is a payload, not a counter.
    [LoggerMessage(EventId = 6, Level = LogLevel.Debug, Message = "Dropped {AuthorizationBytes}")]
    public static partial void AuthorizationDropped(ILogger logger, long authorizationBytes);
}
