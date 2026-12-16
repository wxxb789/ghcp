using Microsoft.Extensions.Logging;

namespace Ghcp.Features.RequestActivity;

public static partial class RequestActivityLog
{
    private const string Template = "Request completed in {elapsedMs} ms for {model}";

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = Template)]
    public static partial void RequestCompleted(ILogger logger, long elapsedMs, string model);

    // Usage counters are numbers, not payloads: *Tokens, *Count and *Bytes placeholders are allowlisted.
    [LoggerMessage(EventId = 2, Level = LogLevel.Debug, Message = "Usage {InputTokens} tokens over {TokenCount} counts, {BodyBytes} bytes")]
    public static partial void Usage(ILogger logger, long inputTokens, int tokenCount, long bodyBytes);

    public static void Emit(ILogger logger, int statusCode)
    {
        logger.LogInformation("Handled request with status {statusCode}", statusCode);
    }
}
