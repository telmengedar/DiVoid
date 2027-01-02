using System.Net;
using System.Net.Sockets;

namespace Backend.tests.Fixtures;

/// <summary>A port in front of the database server which behaves like a bad network or a server without TLS.</summary>
public sealed class QueryProxy : IDisposable {
    readonly CancellationTokenSource stopped = new();
    readonly TcpListener listener = new(IPAddress.Loopback, 0);
    readonly string host;
    readonly int port;
    readonly long answered;
    readonly bool tls;
    readonly bool keeps;
    readonly TimeSpan later;
    long passed;
    volatile bool mended;
    volatile bool stalled;

    /// <summary>Opens the port.</summary>
    /// <param name="settings">The settings of the access, which are pointed at the port.</param>
    /// <param name="answered">The bytes of the server which all connections together pass on before every one of them stalls.</param>
    /// <param name="tls">Whether TLS is passed to the server, otherwise it is refused as by a server without it.</param>
    /// <param name="keeps">Whether the connection to the server stays open when the client has gone.</param>
    /// <param name="later">How long every connection after the first waits before it reaches the server.</param>
    public QueryProxy(Dictionary<string, string?> settings, long answered = long.MaxValue, bool tls = true, bool keeps = false,
        TimeSpan later = default) {
        host = settings["Scripts:Access:db:Host"]!;
        port = int.Parse(settings["Scripts:Access:db:Port"]!);
        this.answered = answered;
        this.tls = tls;
        this.keeps = keeps;
        this.later = later;
        listener.Start();
        settings["Scripts:Access:db:Host"] = IPAddress.Loopback.ToString();
        settings["Scripts:Access:db:Port"] = ((IPEndPoint)listener.LocalEndpoint).Port.ToString();
        _ = AcceptAsync();
    }

    /// <summary>Whether bytes of the server have been held back.</summary>
    public bool Stalled => stalled;

    /// <summary>Lets the answers of connections opened from now on pass.</summary>
    public void Mend() => mended = true;

    /// <inheritdoc />
    public void Dispose() {
        stopped.Cancel();
        listener.Dispose();
    }

    async Task AcceptAsync() {
        try {
            for (TimeSpan wait = default;; wait = later)
                _ = CarryAsync(await listener.AcceptTcpClientAsync(stopped.Token), wait);
        } catch (OperationCanceledException) {
        }
    }

    async Task CarryAsync(TcpClient client, TimeSpan wait) {
        using TcpClient near = client;
        using TcpClient far = new();
        try {
            await Task.Delay(wait, stopped.Token);
            await far.ConnectAsync(host, port, stopped.Token);
            if (!tls)
                await RefuseTlsAsync(near.GetStream());
            Task asked = near.GetStream().CopyToAsync(far.GetStream(), stopped.Token);
            Task answers = AnswerAsync(far.GetStream(), near.GetStream(), mended);
            await Task.WhenAny(asked, answers);
            if (keeps)
                await Task.Delay(Timeout.Infinite, stopped.Token);
        } catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException) {
        }
    }

    async Task RefuseTlsAsync(NetworkStream client) {
        byte[] request = new byte[8];
        await client.ReadExactlyAsync(request, stopped.Token);
        await client.WriteAsync("N"u8.ToArray(), stopped.Token);
    }

    async Task AnswerAsync(NetworkStream server, NetworkStream client, bool free) {
        byte[] buffer = new byte[4096];
        int read;
        while ((read = await server.ReadAsync(buffer, stopped.Token)) > 0) {
            long total = free ? 0 : Interlocked.Add(ref passed, read);
            int left = (int)Math.Clamp(answered - (total - read), 0, read);
            await client.WriteAsync(buffer.AsMemory(0, left), stopped.Token);
            if (left < read) {
                stalled = true;
                await Task.Delay(Timeout.Infinite, stopped.Token);
            }
        }
    }
}
