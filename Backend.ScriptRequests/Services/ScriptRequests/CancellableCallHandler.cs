namespace Backend.Services.ScriptRequests;

/// <summary>Cancels a call by the token its request carries, which <c>IHttpService.Send</c> takes none of.</summary>
public sealed class CancellableCallHandler : DelegatingHandler {

    /// <summary>The token of a request.</summary>
    public static readonly HttpRequestOptionsKey<CancellationToken> Cancellation = new("DiVoid.Cancellation");

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
        request.Options.TryGetValue(Cancellation, out CancellationToken own);
        using CancellationTokenSource both = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, own);
        return await base.SendAsync(request, both.Token);
    }
}
