using Microsoft.Extensions.Logging;

namespace Microsoft.Extensions.Logging
{
    [AttributeUsage(AttributeTargets.Parameter)]
    internal sealed class LogPropertiesAttribute : Attribute { }
}

namespace Ghcp.Features.Probe
{
    internal sealed record LogContext(string AccessToken);

    internal static partial class Probe
    {
        [LoggerMessage(1, LogLevel.Debug, "Context {Context}")]
        internal static partial void Write(ILogger logger, [LogProperties] LogContext context);
    }
}
