namespace Backend.Services.Teams;

/// <summary>Forwards the explicit request budget through the qualified Teams HTTP pipeline.</summary>
public sealed class TeamsRequestCancellationHandler : DelegatingHandler {
    /// <summary>The process-local request budget option.</summary>
    internal static readonly HttpRequestOptionsKey<CancellationToken> Budget = new("TeamsRequestBudget");

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
        if (!request.Options.TryGetValue(Budget, out CancellationToken budget))
            throw new InvalidOperationException("An explicit Teams request budget is required.");
        using CancellationTokenSource combined = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, budget);
        return await base.SendAsync(request, combined.Token);
    }
}
