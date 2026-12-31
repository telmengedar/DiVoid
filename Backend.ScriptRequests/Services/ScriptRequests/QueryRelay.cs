using System.Net;
using System.Net.Sockets;

namespace Backend.Services.ScriptRequests;

/// <summary>
/// The network way of one query: a port on the loopback address which carries the bytes to the database and back, and which
/// DiVoid can cut. Closing a connection of the driver takes no limit, so the end of a run is bounded here.
/// </summary>
public sealed class QueryRelay : IAsyncDisposable {
    readonly CancellationTokenSource cut = new();
    readonly TcpListener listener = new(IPAddress.Loopback, 0);
    readonly Task accepting;

    /// <summary>Opens the port.</summary>
    /// <param name="id">The request, for the log.</param>
    /// <param name="host">The database server.</param>
    /// <param name="port">Its port.</param>
    /// <param name="logger">The log.</param>
    public QueryRelay(long id, string host, int port, ILogger logger) {
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        accepting = AcceptAsync(id, host, port, logger);
    }

    /// <summary>The port on the loopback address.</summary>
    public int Port { get; }

    /// <summary>Cuts every connection once the time has passed. A later call replaces the time.</summary>
    /// <param name="after">The time which is left.</param>
    public void CutAfter(TimeSpan after) => cut.CancelAfter(after);

    /// <inheritdoc />
    public async ValueTask DisposeAsync() {
        await cut.CancelAsync();
        await accepting;
        cut.Dispose();
    }

    async Task AcceptAsync(long id, string host, int port, ILogger logger) {
        List<Task> carried = [];
        using (listener) {
            try {
                while (true)
                    carried.Add(CarryAsync(await listener.AcceptTcpClientAsync(cut.Token), id, host, port, logger));
            } catch (OperationCanceledException) {
                await Task.WhenAll(carried);
            }
        }
    }

    async Task CarryAsync(TcpClient near, long id, string host, int port, ILogger logger) {
        using TcpClient driver = near;
        using TcpClient far = new();
        try {
            await far.ConnectAsync(host, port, cut.Token);
            await await Task.WhenAny(driver.GetStream().CopyToAsync(far.GetStream(), cut.Token),
                far.GetStream().CopyToAsync(driver.GetStream(), cut.Token));
        } catch (Exception exception) {
            if (!cut.IsCancellationRequested)
                logger.LogWarning(exception, "event=script-request.query.connection.broken id={Id}", id);
        }
    }
}
