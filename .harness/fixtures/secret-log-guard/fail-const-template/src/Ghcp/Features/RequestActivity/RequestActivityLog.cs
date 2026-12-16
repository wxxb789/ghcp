using Microsoft.Extensions.Logging;

namespace Ghcp.Features.RequestActivity;

public static partial class RequestActivityLog
{
    // The template lives in a const, so the attribute itself carries no literal to inspect.
    private const string Template = "Upstream rejected the call: {Authorization}";

    [LoggerMessage(EventId = 4, Level = LogLevel.Debug, Message = Template)]
    public static partial void Rejected(ILogger logger, string authorization);
}
