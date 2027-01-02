using System.Reflection;
using Pooshit.Ocelot.Clients;

namespace Backend.tests.Fixtures;

/// <summary>
/// forwards every call to a real client and lets a test see or change what is sent
/// </summary>
public class InterposingClient : DispatchProxy {
    IDBClient inner = null!;

    /// <summary>
    /// called with every statement and its parameters before they are forwarded; parameters may be replaced
    /// </summary>
    public Action<string, object?[]>? OnStatement { get; set; }

    /// <summary>
    /// called before a transaction is opened
    /// </summary>
    public Action? OnTransaction { get; set; }

    /// <summary>
    /// statements which were sent to change data
    /// </summary>
    public List<string> Writes { get; } = [];

    /// <summary>
    /// wraps a real client
    /// </summary>
    /// <param name="real">client all calls are forwarded to</param>
    /// <param name="control">the control of the returned client</param>
    /// <returns>client to hand to the entity manager</returns>
    public static IDBClient Wrap(IDBClient real, out InterposingClient control) {
        IDBClient proxy = Create<IDBClient, InterposingClient>();
        control = (InterposingClient)(object)proxy;
        control.inner = real;
        return proxy;
    }

    /// <inheritdoc />
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) {
        if (targetMethod!.Name == nameof(IDBClient.Transaction))
            OnTransaction?.Invoke();

        string? statement = args?.OfType<string>().FirstOrDefault();
        if (statement != null) {
            string verb = statement.TrimStart().Split(' ')[0].ToUpperInvariant();
            if (verb is "INSERT" or "UPDATE" or "DELETE")
                Writes.Add(statement);
            int index = Array.FindIndex(args!, a => a is IEnumerable<object>);
            if (index >= 0) {
                object?[] parameters = ((IEnumerable<object>)args![index]!).ToArray();
                OnStatement?.Invoke(statement, parameters);
                args[index] = parameters;
            }
            else OnStatement?.Invoke(statement, []);
        }

        try {
            return targetMethod.Invoke(inner, args);
        } catch (TargetInvocationException ex) {
            throw ex.InnerException!;
        }
    }
}
