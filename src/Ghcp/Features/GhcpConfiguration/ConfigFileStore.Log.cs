using Microsoft.Extensions.Logging;

namespace Ghcp.Features.GhcpConfiguration;

public sealed partial class ConfigFileStore
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to write config.json: {Reason}")]
    private static partial void LogFailedWrite(ILogger logger, string reason);
}
