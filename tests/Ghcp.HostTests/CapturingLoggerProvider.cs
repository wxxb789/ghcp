using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Ghcp.HostTests;

public sealed class CapturingLoggerProvider : ILoggerProvider
{
    public ConcurrentQueue<string> Messages { get; } = new();

    public ConcurrentQueue<LogRecord> Records { get; } = new();

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, this);

    public void Dispose()
    {
    }

    public sealed record LogRecord(
        LogLevel Level,
        string Category,
        EventId EventId,
        string Message,
        IReadOnlyDictionary<string, object?> State);

    private sealed class CapturingLogger(string category, CapturingLoggerProvider provider) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            string message = formatter(state, exception);
            string rendered = $"[{logLevel}] {category}: {message}";
            if (exception is not null)
            {
                rendered += " | " + exception.Message;
            }

            provider.Messages.Enqueue(rendered);

            var properties = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (state is IEnumerable<KeyValuePair<string, object?>> structured)
            {
                foreach ((string key, object? value) in structured)
                {
                    properties[key] = value;
                }
            }

            provider.Records.Enqueue(new LogRecord(logLevel, category, eventId, message, properties));
        }
    }
}
