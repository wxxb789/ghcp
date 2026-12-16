using Microsoft.Extensions.Logging;

namespace Ghcp.Features.RequestActivity;

public static partial class RequestActivityLog
{
    // The template lives in a sibling class of the same project, so the attribute carries no literal.
    [LoggerMessage(EventId = 4, Level = LogLevel.Debug, Message = RequestActivityTemplates.Rejected)]
    public static partial void Rejected(ILogger logger, string authorization);
}
