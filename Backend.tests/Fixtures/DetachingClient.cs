#nullable enable
using System.Data;
using System.Data.Common;
using System.Reflection;
using Moq;
using Moq.Protected;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Info;

namespace Backend.tests.Fixtures;

/// <summary>
/// forwards every call to a real client, except that a chosen number of transactions touch no database
/// </summary>
public class DetachingClient : DispatchProxy {
    IDBClient inner = null!;
    int detached;

    /// <summary>
    /// wraps a real client
    /// </summary>
    /// <param name="real">client the other calls are forwarded to</param>
    /// <param name="client">the control of the returned client</param>
    /// <returns>client to hand to the entity manager</returns>
    public static IDBClient Wrap(IDBClient real, out DetachingClient client) {
        IDBClient proxy = Create<IDBClient, DetachingClient>();
        client = (DetachingClient)(object)proxy;
        client.inner = real;
        return proxy;
    }

    /// <summary>
    /// detaches the next transactions from the database
    /// </summary>
    /// <param name="count">number of transactions which open no connection and hold no lock</param>
    public void Detach(int count) => Volatile.Write(ref detached, count);

    /// <inheritdoc />
    protected override object? Invoke(MethodInfo? method, object?[]? arguments) {
        if (method!.Name != nameof(IDBClient.Transaction) || Interlocked.Decrement(ref detached) < 0)
            return method.Invoke(inner, arguments);

        Mock<DbConnection> connection = new();
        connection.Protected().Setup<DbTransaction>("BeginDbTransaction", ItExpr.IsAny<IsolationLevel>()).Returns(new Mock<DbTransaction>().Object);
        return ClientFactory.Create(connection.Object, new SQLiteInfo()).Transaction();
    }
}
