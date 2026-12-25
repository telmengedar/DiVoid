using Microsoft.Extensions.Logging;

namespace Backend.tests.Fixtures;

/// <summary>
/// logger which keeps the formatted text of every message it receives
/// </summary>
/// <typeparam name="T">category type</typeparam>
public class ListLogger<T> : ILogger<T>
{
    readonly List<string> messages = [];
    readonly List<LogLevel> levels = [];
    readonly List<Exception?> exceptions = [];

    /// <summary>
    /// formatted messages logged so far, in order
    /// </summary>
    public string[] Messages
    {
        get {
            lock (messages)
                return messages.ToArray();
        }
    }

    /// <summary>
    /// levels of the messages logged so far, in the order of <see cref="Messages"/>
    /// </summary>
    public LogLevel[] Levels
    {
        get {
            lock (messages)
                return levels.ToArray();
        }
    }

    /// <summary>
    /// exceptions of the messages logged so far, in the order of <see cref="Messages"/>
    /// </summary>
    public Exception?[] Exceptions
    {
        get {
            lock (messages)
                return exceptions.ToArray();
        }
    }

    /// <inheritdoc/>
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    /// <inheritdoc/>
    public bool IsEnabled(LogLevel logLevel) => true;

    /// <inheritdoc/>
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (messages) {
            messages.Add(formatter(state, exception));
            levels.Add(logLevel);
            exceptions.Add(exception);
        }
    }
}
