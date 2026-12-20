using Microsoft.Extensions.Logging;

#pragma warning disable SYSLIB1014

namespace Ghcp.Features.Probe;

internal static partial class Probe
{
    [LoggerMessage(message: Templates.Diagnostic, level: LogLevel.Debug, eventId: 1)]
    internal static partial void Write(ILogger logger, int diagnosticCode);
}

internal static class Templates
{
    internal const string Diagnostic = "Diagnostic {DiagnosticCode}";
}
