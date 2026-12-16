using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Ghcp.HostTests;

public sealed class CapturingLoggerProvider : ILoggerProvider
{
    public ConcurrentQueue<string> Messages { get; } = new();

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, Messages);

    public void Dispose()
    {
    }

    private sealed class CapturingLogger(string category, ConcurrentQueue<string> messages) : ILogger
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
            string rendered = $"[{logLevel}] {category}: {formatter(state, exception)}";
            if (exception is not null)
            {
                rendered += " | " + exception.Message;
            }

            messages.Enqueue(rendered);
        }
    }
}
