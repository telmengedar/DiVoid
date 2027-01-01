using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Backend.tests.Fixtures;

/// <summary>A database server with TLS which asks one login for what it is told to and keeps what comes back.</summary>
public sealed class QueryServerStandIn : IDisposable {
    static readonly byte[] Welcome = [.. "S\0\0\0\u0018server_version\017.0\0"u8, .. "Z\0\0\0\u0005I"u8];

    readonly CancellationTokenSource stopped = new(TimeSpan.FromSeconds(30));
    readonly TcpListener listener = new(IPAddress.Loopback, 0);

    /// <summary>Opens the port and waits for one login.</summary>
    /// <param name="method">The number of the authentication the server asks for, 0 to ask for none.</param>
    /// <param name="salt">What follows the number.</param>
    public QueryServerStandIn(int method, params byte[] salt) {
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Answer = ServeAsync(method, salt);
    }

    /// <summary>The port on the loopback address.</summary>
    public int Port { get; }

    /// <summary>What the client sent after it was asked, empty when it sent nothing and left.</summary>
    public Task<byte[]> Answer { get; }

    /// <inheritdoc />
    public void Dispose() {
        stopped.Cancel();
        listener.Dispose();
    }

    async Task<byte[]> ServeAsync(int method, byte[] salt) {
        using TcpClient client = await listener.AcceptTcpClientAsync(stopped.Token);
        await client.GetStream().ReadExactlyAsync(new byte[8], stopped.Token);
        await client.GetStream().WriteAsync("S"u8.ToArray(), stopped.Token);
        using X509Certificate2 certificate = Certificate();
        await using SslStream encrypted = new(client.GetStream());
        await encrypted.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, stopped.Token);
        byte[] length = new byte[4];
        await encrypted.ReadExactlyAsync(length, stopped.Token);
        await encrypted.ReadExactlyAsync(new byte[BinaryPrimitives.ReadInt32BigEndian(length) - 4], stopped.Token);

        byte[] request = new byte[9 + salt.Length];
        request[0] = (byte)'R';
        BinaryPrimitives.WriteInt32BigEndian(request.AsSpan(1), 8 + salt.Length);
        BinaryPrimitives.WriteInt32BigEndian(request.AsSpan(5), method);
        salt.CopyTo(request, 9);
        await encrypted.WriteAsync(method == 0 ? request.Concat(Welcome).ToArray() : request, stopped.Token);

        byte[] received = new byte[1024];
        int read = await encrypted.ReadAsync(received, stopped.Token);
        return received[..read];
    }

    static X509Certificate2 Certificate() {
        using RSA key = RSA.Create(2048);
        CertificateRequest request = new("CN=stand-in", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
    }
}
