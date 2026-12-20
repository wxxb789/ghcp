using Microsoft.Extensions.Logging;

namespace Ghcp.Features.Probe;

internal static partial class Probe
{
    // The generator binds names case-insensitively, but the emitted key keeps template casing.
    // Cover both the static Define-backed path and the dynamic generated state path.

    [LoggerMessage(1, LogLevel.Debug, "Sending {AccessToken}")]
    internal static partial void Static(ILogger logger, string accesstoken);

    [LoggerMessage(EventId = 2, Message = "Received {AccessToken,10}")]
    internal static partial void Dynamic(ILogger logger, LogLevel level, string accesstoken);

    [LoggerMessage(3, LogLevel.Debug, "Literal {{AccessToken}}, status {StatusCode}")]
    internal static partial void Escaped(ILogger logger, int statusCode);

    [LoggerMessage(4, LogLevel.Debug, "Credentials {@AccessToken,10}")]
    internal static partial void Destructure(ILogger logger, string accesstoken);

    [LoggerMessage(5, LogLevel.Debug, "Count {@InputTokens}")]
    internal static partial void DestructuredCount(ILogger logger, int inputTokens);
}
