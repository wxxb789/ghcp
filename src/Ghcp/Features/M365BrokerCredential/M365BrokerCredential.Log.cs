using Microsoft.Extensions.Logging;

namespace Ghcp.Features.M365BrokerCredential;

public sealed partial class M365BrokerCredential
{
    [LoggerMessage(EventId = 1901, Level = LogLevel.Information, Message = "{Notice}")]
    private static partial void LogInstallNotice(ILogger logger, string notice);
}
