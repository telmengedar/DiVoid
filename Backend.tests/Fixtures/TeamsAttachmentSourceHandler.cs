using System.Collections.Concurrent;

namespace Backend.tests.Fixtures;

/// <summary>Injected provider stream boundary; never opens external sockets.</summary>
public sealed class TeamsAttachmentSourceHandler : HttpMessageHandler {
    /// <summary>The request URI and credential observations.</summary>
    public ConcurrentQueue<(string Uri, bool Bearer)> Requests { get; } = new();

    /// <summary>The bounded local response implementation.</summary>
    public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Respond { get; set; } =
        (_, _) => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) });

    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
        Requests.Enqueue((request.RequestUri!.OriginalString, request.Headers.Authorization?.Scheme == "Bearer"));
        return Respond(request, cancellationToken);
    }
}
