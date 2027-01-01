using Microsoft.Extensions.Logging;

namespace Backend.tests.Fixtures;

/// <summary>Cancels a source once a message holding a text is logged.</summary>
/// <param name="text">The text.</param>
/// <param name="source">What is cancelled.</param>
public sealed class CancelOnLog(string text, CancellationTokenSource source) : ILoggerProvider, ILogger {
    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName) => this;

    /// <inheritdoc />
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    /// <inheritdoc />
    public bool IsEnabled(LogLevel logLevel) => true;

    /// <inheritdoc />
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter) {
        if (formatter(state, exception).Contains(text))
            source.Cancel();
    }

    /// <inheritdoc />
    public void Dispose() { }
}
