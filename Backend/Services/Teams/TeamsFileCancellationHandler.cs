namespace Backend.Services.Teams;

/// <summary>Forwards the explicit file-write budget through the pinned IHttpService handler pipeline.</summary>
public sealed class TeamsFileCancellationHandler : DelegatingHandler {
    /// <summary>The process-local request option; never serialized as a transport header.</summary>
    internal static readonly HttpRequestOptionsKey<CancellationToken> Budget = new("TeamsFileWriteBudget");

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
        if (!request.Options.TryGetValue(Budget, out CancellationToken budget))
            throw new InvalidOperationException("An explicit file-write budget is required.");
        using CancellationTokenSource combined = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, budget);
        return await base.SendAsync(request, combined.Token);
    }
}
