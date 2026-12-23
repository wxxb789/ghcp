using Microsoft.Extensions.Logging;

namespace Ghcp.Features.GhcpConfiguration;

/// <summary>Formats structured configuration warnings for commands that supply a text sink.</summary>
internal sealed partial class ConfigurationWarningLogger(Action<string> warn) : ILogger
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter) => warn(formatter(state, exception));
}
