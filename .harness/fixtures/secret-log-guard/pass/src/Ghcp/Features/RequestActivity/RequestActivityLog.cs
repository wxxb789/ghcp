using Microsoft.Extensions.Logging;

namespace Ghcp.Features.RequestActivity;

public static partial class RequestActivityLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Request completed in {elapsedMs} ms for {model}")]
    public static partial void RequestCompleted(ILogger logger, long elapsedMs, string model);

    public static void Emit(ILogger logger, int statusCode)
    {
        logger.LogInformation("Handled request with status {statusCode}", statusCode);
    }
}
