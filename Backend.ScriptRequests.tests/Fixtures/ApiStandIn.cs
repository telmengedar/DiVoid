using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Backend.tests.Fixtures;

/// <summary>A loopback API with a token endpoint which records what it does.</summary>
public sealed class ApiStandIn : IDisposable {
    /// <summary>The token the stand-in hands out.</summary>
    public const string AccessToken = "issued-access-token";

    readonly TcpListener listener = new(IPAddress.Loopback, 0);
    readonly CancellationTokenSource closing = new();
    readonly X509Certificate2? certificate;
    readonly bool closesAfterAnswer;
    int connections;

    /// <summary>Starts a stand-in.</summary>
    /// <param name="tls">Whether it speaks https.</param>
    /// <param name="closesAfterAnswer">Whether every request needs a connection of its own.</param>
    public ApiStandIn(bool tls = true, bool closesAfterAnswer = false) {
        this.closesAfterAnswer = closesAfterAnswer;
        if (tls) {
            using RSA rsa = RSA.Create(2048);
            CertificateRequest request = new("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using X509Certificate2 created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
            certificate = X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), null);
        }

        listener.Start();
        Address = $"{(tls ? "https" : "http")}://localhost:{((IPEndPoint)listener.LocalEndpoint).Port}";
        _ = AcceptAsync();
    }

    /// <summary>The origin of the stand-in.</summary>
    public string Address { get; }

    /// <summary>The address of its token endpoint.</summary>
    public string TokenAddress => Address + "/token";

    /// <summary>What a GET of a path answers, and what a PUT replaces.</summary>
    public ConcurrentDictionary<string, string> Records { get; } = new();

    /// <summary>Every request received, token requests included.</summary>
    public ConcurrentQueue<ApiRequest> Requests { get; } = new();

    /// <summary>Answers a request in place of the default, null to keep the default.</summary>
    public Func<ApiRequest, ApiAnswer?> Behaviour { get; set; } = _ => null;

    /// <summary>Set when the caller closed the connection of an unanswered request.</summary>
    public TaskCompletionSource Abandoned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The requests which change something.</summary>
    public ApiRequest[] Writes => Requests.Where(request => request.Method != "GET" && request.Target != "/token").ToArray();

    /// <summary>A transport which trusts this stand-in, for a caller built by hand.</summary>
    /// <returns>The handler.</returns>
    public SocketsHttpHandler Handler() {
        SocketsHttpHandler handler = new() { AllowAutoRedirect = false, UseCookies = false };
        Trust(handler);
        return handler;
    }

    /// <summary>Lets a transport trust the certificate of this stand-in.</summary>
    /// <param name="handler">The transport.</param>
    public void Trust(SocketsHttpHandler handler) => handler.SslOptions.RemoteCertificateValidationCallback =
        (_, presented, _, _) => presented?.GetCertHashString() == certificate?.GetCertHashString();

    /// <inheritdoc />
    public void Dispose() {
        closing.Cancel();
        listener.Stop();
        certificate?.Dispose();
    }

    async Task AcceptAsync() {
        while (!closing.IsCancellationRequested) {
            TcpClient client;
            try {
                client = await listener.AcceptTcpClientAsync(closing.Token);
            } catch (Exception) when (closing.IsCancellationRequested) {
                return;
            }

            _ = ServeAsync(client, Interlocked.Increment(ref connections));
        }
    }

    async Task ServeAsync(TcpClient client, int connection) {
        using TcpClient held = client;
        try {
            Stream stream = client.GetStream();
            if (certificate != null) {
                SslStream secured = new(stream);
                await secured.AuthenticateAsServerAsync(certificate);
                stream = secured;
            }

            while (await ReadAsync(stream, connection) is { } request) {
                Requests.Enqueue(request);
                ApiAnswer answer = Behaviour(request) ?? Default(request);
                if (answer.Drop)
                    return;
                if (answer.Hang) {
                    await stream.ReadAtLeastAsync(new byte[1], 1, false, closing.Token);
                    Abandoned.TrySetResult();
                    return;
                }

                if (answer.Raw != null) {
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(answer.Raw), closing.Token);
                    await stream.FlushAsync(closing.Token);
                    return;
                }

                byte[] body = Encoding.UTF8.GetBytes(answer.Body);
                string head = $"HTTP/1.1 {answer.Status} Stand-in\r\nContent-Length: {body.Length}\r\nContent-Type: application/json\r\n";
                if (answer.Location != null)
                    head += $"Location: {answer.Location}\r\n";
                if (closesAfterAnswer)
                    head += "Connection: close\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head + "\r\n"), closing.Token);
                await stream.WriteAsync(body, closing.Token);
                await stream.FlushAsync(closing.Token);
                if (closesAfterAnswer)
                    return;
            }
        } catch (Exception) {
            Abandoned.TrySetResult();
        }
    }

    ApiAnswer Default(ApiRequest request) {
        if (request.Target == "/token")
            return new(Body: $"{{\"access_token\":\"{AccessToken}\"}}");

        if (request.Method == "GET")
            return Records.TryGetValue(request.Target, out string? record) ? new(Body: record) : new(404);

        if (request.Method == "PUT")
            Records[request.Target] = request.Body;
        return new();
    }

    async Task<ApiRequest?> ReadAsync(Stream stream, int connection) {
        List<byte> head = [];
        byte[] one = new byte[1];
        while (head.Count < 4 || head[^4] != '\r' || head[^3] != '\n' || head[^2] != '\r' || head[^1] != '\n') {
            if (await stream.ReadAsync(one, closing.Token) == 0)
                return null;
            head.Add(one[0]);
        }

        string[] lines = Encoding.ASCII.GetString(head.ToArray()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        string[] start = lines[0].Split(' ');
        string? length = lines.FirstOrDefault(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
        byte[] body = new byte[length == null ? 0 : int.Parse(length.Split(':')[1])];
        await stream.ReadExactlyAsync(body, closing.Token);
        return new(start[0], start[1], lines[1..], Encoding.UTF8.GetString(body), connection);
    }
}
