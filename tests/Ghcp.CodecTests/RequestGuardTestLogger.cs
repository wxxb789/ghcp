using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Ghcp.CodecTests;

internal sealed class RequestGuardTestLogger<T> : ILogger<T>
{
    internal ConcurrentQueue<Warning> Warnings { get; } = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (logLevel == LogLevel.Warning)
        {
            object? seconds = state is IEnumerable<KeyValuePair<string, object?>> properties
                ? properties.FirstOrDefault(static pair => pair.Key == "Seconds").Value
                : null;
            Warnings.Enqueue(new Warning(eventId.Name, seconds as long?, formatter(state, exception)));
        }
    }

    internal readonly record struct Warning(string? EventName, long? Seconds, string Message);
}
