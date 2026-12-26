using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

/// <summary>
/// What the server under test wrote to its log at warning or above, so that a test can read it as
/// whoever runs the host would.
/// </summary>
public sealed class CapturedLog :
    ILoggerProvider
{
    readonly ConcurrentQueue<LogLine> lines = new();

    public IReadOnlyCollection<LogLine> Lines => lines;

    public ILogger CreateLogger(string categoryName) =>
        new Category(categoryName, lines);

    public void Dispose()
    {
    }

    sealed class Category(string name, ConcurrentQueue<LogLine> lines) :
        ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull =>
            null;

        public bool IsEnabled(LogLevel logLevel) =>
            logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                lines.Enqueue(new(name, logLevel, formatter(state, exception)));
            }
        }
    }
}

public sealed record LogLine(string Category, LogLevel Level, string Text);
