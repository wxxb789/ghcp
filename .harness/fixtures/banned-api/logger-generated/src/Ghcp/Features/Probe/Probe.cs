using Microsoft.Extensions.Logging;

namespace Ghcp.Features.Probe;

public static partial class Probe
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Decision {Value}")]
    public static partial void Record(ILogger logger, string value);
}
