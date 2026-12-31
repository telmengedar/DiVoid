using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Backend.Services.ScriptRequests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backend.tests.Tests;

/// <summary>The port a query reaches its database through.</summary>
[TestFixture, Parallelizable]
public sealed class QueryRelayTests {
    static QueryRelay Relay(int port) =>
        new(1, IPAddress.Loopback.ToString(), port, TimeSpan.FromMinutes(1), NullLogger.Instance);

    static IPEndPoint[] Listening(int port) =>
        IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Where(listener => listener.Port == port).ToArray();

    [Test, Parallelizable, Category("Unit")]
    public async Task QueryRelay_WhileOpen_ListensOnTheLoopbackAddressOnly() {
        await using QueryRelay relay = Relay(5432);

        IPEndPoint[] listening = Listening(relay.Port);

        Assert.That(listening.Select(endpoint => endpoint.Address), Is.EqualTo(new[] { IPAddress.Loopback }));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task DisposeAsync_OpenRelay_ClosesThePort() {
        QueryRelay relay = Relay(5432);
        Assert.That(Listening(relay.Port), Is.Not.Empty);

        await relay.DisposeAsync();

        Assert.That(Listening(relay.Port), Is.Empty);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task DisposeAsync_ServerStallsInTheHandshake_EndsTheConnection() {
        using TcpListener server = new(IPAddress.Loopback, 0);
        server.Start();
        QueryRelay relay = Relay(((IPEndPoint)server.LocalEndpoint).Port);
        using TcpClient driver = new();
        await driver.ConnectAsync(IPAddress.Loopback, relay.Port);
        using TcpClient database = await server.AcceptTcpClientAsync();
        await database.GetStream().ReadExactlyAsync(new byte[8]);
        await database.GetStream().WriteAsync("S"u8.ToArray());
        byte[] hello = new byte[1];
        await database.GetStream().ReadExactlyAsync(hello);
        Assert.That(hello[0], Is.EqualTo(0x16));

        await relay.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        await database.GetStream().CopyToAsync(Stream.Null).WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CutAfter_CalledAgain_DoesNotPutTheCutOff() {
        using TcpListener server = new(IPAddress.Loopback, 0);
        server.Start();
        await using QueryRelay relay = Relay(((IPEndPoint)server.LocalEndpoint).Port);
        using TcpClient driver = new();
        await driver.ConnectAsync(IPAddress.Loopback, relay.Port);
        using TcpClient database = await server.AcceptTcpClientAsync();

        await database.GetStream().ReadExactlyAsync(new byte[8]);

        relay.CutAfter(TimeSpan.FromMilliseconds(100));
        relay.CutAfter(TimeSpan.FromMinutes(1));
        int read = await database.GetStream().ReadAsync(new byte[1]).AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.That(read, Is.Zero);
    }
}
