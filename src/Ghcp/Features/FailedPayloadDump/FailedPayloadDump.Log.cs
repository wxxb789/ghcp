using Microsoft.Extensions.Logging;

namespace Ghcp.Features.FailedPayloadDump;

/// <summary>Warning-only diagnostics: a file name on success, a bounded reason on failure. Never payloads.</summary>
public sealed partial class FailedPayloadDump
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Dumped failed /responses payload -> {File}")]
    private static partial void LogDumped(ILogger logger, string file);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Failed payload dump skipped: {Reason}")]
    private static partial void LogSkipped(ILogger logger, string reason);
}
