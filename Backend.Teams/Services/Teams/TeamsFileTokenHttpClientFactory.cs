using Microsoft.Identity.Client;

namespace Backend.Services.Teams;

/// <summary>The isolated file federation token transport.</summary>
/// <param name="clients">The configured HTTP client factory.</param>
public sealed class TeamsFileTokenHttpClientFactory(IHttpClientFactory clients) : IMsalHttpClientFactory {
    /// <inheritdoc />
    public HttpClient GetHttpClient() => clients.CreateClient("TeamsFileTokens");
}
