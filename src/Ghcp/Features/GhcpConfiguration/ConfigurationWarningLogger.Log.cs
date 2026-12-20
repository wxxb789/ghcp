using Microsoft.Extensions.Logging;

namespace Ghcp.Features.GhcpConfiguration;

internal sealed partial class ConfigurationWarningLogger
{
    [LoggerMessage(EventId = 3501, Level = LogLevel.Warning, Message = "Invalid --{Option} value \"{RawValue}\". {Fallback}")]
    internal static partial void InvalidNumericOption(ILogger logger, string option, string rawValue, string fallback);

    [LoggerMessage(EventId = 3502, Level = LogLevel.Warning, Message = "config.json contains invalid overloadFallbacks entries: {Sources}. Ignoring those entries.")]
    internal static partial void InvalidOverloadFallbackEntries(ILogger logger, string sources);

    [LoggerMessage(EventId = 3503, Level = LogLevel.Warning, Message = "config.json has invalid fields: {Fields} Using defaults for invalid fields.")]
    internal static partial void InvalidFields(ILogger logger, string fields);
}
