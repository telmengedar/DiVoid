using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Data.Sqlite;
using Npgsql;
using Pooshit.Ocelot.Entities;

namespace Backend.tests.Fixtures;

/// <summary>Forwards the real entity manager while synchronizing three identified preclaim transactions.</summary>
public class TeamsClaimRendezvous : DispatchProxy, ILoggerProvider, ILogger {
    IEntityManager inner = null!;
    IHttpContextAccessor contexts = null!;
    readonly ConcurrentDictionary<string, ConcurrentQueue<string>> traces = new();
    readonly TaskCompletionSource arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    int arrivals;
    volatile bool armed;

    /// <summary>The request header used only by this isolated fixture.</summary>
    public const string Header = "X-Teams-Claim-Probe";

    /// <summary>Completes once all three requests have reached their preclaim transaction boundary.</summary>
    public Task AllArrived => arrived.Task;

    /// <summary>Returns safe request phase and exception metadata.</summary>
    public string Evidence => string.Join(";", traces.OrderBy(pair => pair.Key).Select(pair => pair.Key + ":" + string.Join(",", pair.Value)));

    /// <summary>Creates the forwarding entity manager and its test-only rendezvous.</summary>
    /// <param name="manager">The actual isolated persistence manager.</param>
    /// <param name="contexts">The test server's request accessor.</param>
    /// <param name="gate">The controlling fixture.</param>
    /// <returns>The forwarding manager.</returns>
    public static IEntityManager Wrap(IEntityManager manager, IHttpContextAccessor contexts, out TeamsClaimRendezvous gate) {
        IEntityManager proxy = Create<IEntityManager, TeamsClaimRendezvous>();
        gate = (TeamsClaimRendezvous)(object)proxy;
        gate.inner = manager;
        gate.contexts = contexts;
        return proxy;
    }

    /// <summary>Starts observing the three identified free-send requests.</summary>
    public void Arm() => armed = true;

    /// <summary>Releases every preclaim transaction without altering its database behavior.</summary>
    public void Release() => release.TrySetResult();

    /// <summary>Records safe metadata for the completed public response.</summary>
    /// <param name="id">The synthetic request number.</param>
    /// <param name="status">The observed HTTP status.</param>
    /// <param name="code">The optional bounded public error code.</param>
    public void Response(int id, int status, string? code) =>
        Trace(id.ToString(), $"response={status}/{code}");

    void Trace(string id, string phase) => traces.GetOrAdd(id, _ => new()).Enqueue(phase);

    string? RequestId() {
        string? value = contexts.HttpContext?.Request.Headers[Header].ToString();
        return value is "1" or "2" or "3" ? value : null;
    }

    /// <inheritdoc />
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) {
        string? id = armed ? RequestId() : null;
        if (id != null && targetMethod!.Name == "Load" && targetMethod.IsGenericMethod)
            Trace(id, "load=" + targetMethod.GetGenericArguments()[0].Name);
        if (id != null && targetMethod!.Name == "Transaction") {
            Trace(id, "preclaim");
            if (Interlocked.Increment(ref arrivals) == 3)
                arrived.TrySetResult();
            release.Task.WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
            Trace(id, "transaction-start");
        }
        try {
            object? result = targetMethod!.Invoke(inner, args);
            if (id != null && targetMethod.Name == "Transaction")
                Trace(id, "transaction-created");
            return result;
        } catch (TargetInvocationException exception) when (exception.InnerException != null) {
            if (id != null)
                Trace(id, "exception=" + Causes(exception.InnerException));
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }

    static string Causes(Exception exception) {
        string code = exception is SqliteException sqlite ? $"[sqlite={sqlite.SqliteErrorCode}/{sqlite.SqliteExtendedErrorCode}]" :
            exception is PostgresException postgres ? $"[sqlstate={postgres.SqlState}]" : "";
        IEnumerable<Exception> children = exception is AggregateException aggregate ? aggregate.InnerExceptions :
            exception.InnerException == null ? [] : [exception.InnerException];
        return exception.GetType().FullName + code + string.Concat(children.Select(child => "->" + Causes(child)));
    }

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName) => this;

    /// <inheritdoc />
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    /// <inheritdoc />
    public bool IsEnabled(LogLevel logLevel) => true;

    /// <inheritdoc />
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter) {
        string? id = armed ? RequestId() : null;
        if (id != null && exception != null)
            Trace(id, "logged=" + Causes(exception));
    }

    /// <inheritdoc />
    public void Dispose() => Release();
}
