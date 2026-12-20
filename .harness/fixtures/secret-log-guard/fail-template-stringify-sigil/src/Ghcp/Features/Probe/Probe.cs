using Microsoft.Extensions.Logging;

namespace Ghcp.Features.Probe;

internal static partial class Probe
{
    // The generator also rejects this key; the guard must identify the sensitive key independently.
    [LoggerMessage(1, LogLevel.Debug, "Credentials {$AccessToken:raw}")]
    internal static partial void Stringify(ILogger logger, string accesstoken);
}
