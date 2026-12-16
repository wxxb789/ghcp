using Microsoft.Extensions.Logging;

namespace Ghcp.Features.RequestActivity;

public static partial class RequestActivityLog
{
    // A credential with a counter-shaped suffix: the allowlist is explicit, so this is not "a count".
    [LoggerMessage(EventId = 5, Level = LogLevel.Debug, Message = "Upstream accepted {AccessTokens}")]
    public static partial void TokensAccepted(ILogger logger, int accessTokens);
}
