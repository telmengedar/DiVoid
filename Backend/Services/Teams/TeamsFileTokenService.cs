using System.Text;
using Microsoft.Identity.Client;

namespace Backend.Services.Teams;

/// <summary>Acquires isolated same-bot file-host tokens using a projected assertion.</summary>
public sealed class TeamsFileTokenService {
    readonly IConfidentialClientApplication application;
    readonly string path;

    /// <summary>Constructs the optional federated file-token profile.</summary>
    /// <param name="options">The transport identity and assertion path.</param>
    /// <param name="transport">The isolated token transport.</param>
    public TeamsFileTokenService(TeamsRoutingOptions options, TeamsFileTokenHttpClientFactory transport) {
        path = options.FederatedTokenFile;
        if (path != null)
            application = ConfidentialClientApplicationBuilder.Create(options.BotAppId)
                .WithAuthority("https://login.microsoftonline.com/organizations")
                .WithClientAssertion(ReadAssertionAsync).WithHttpClientFactory(transport)
                .WithLogging((_, _, _) => { }, Microsoft.Identity.Client.LogLevel.Error, enablePiiLogging: false, enableDefaultPlatformLogging: false).Build();
    }

    async Task<string> ReadAssertionAsync(CancellationToken ct) {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, true);
        byte[] buffer = new byte[65537];
        int size = 0;
        while (size < buffer.Length) {
            int read = await stream.ReadAsync(buffer.AsMemory(size), ct);
            if (read == 0) break;
            size += read;
        }
        if (size > 65536) throw new InvalidOperationException("Invalid projected assertion.");
        string assertion = new UTF8Encoding(false, true).GetString(buffer, 0, size).Trim();
        if (string.IsNullOrWhiteSpace(assertion)) throw new InvalidOperationException("Invalid projected assertion.");
        return assertion;
    }

    /// <summary>Acquires a file-host token for the selected file tenant.</summary>
    /// <param name="host">The qualified original SharePoint hostname.</param>
    /// <param name="tenant">The explicitly selected file tenant.</param>
    /// <param name="ct">The attempt cancellation.</param>
    /// <returns>The request-local bearer token.</returns>
    public async Task<string> GetAsync(string host, string tenant, CancellationToken ct) {
        if (application == null || !Guid.TryParse(tenant, out Guid id) || id == Guid.Empty ||
            !Uri.TryCreate("https://" + host, UriKind.Absolute, out Uri uri) || !TeamsAttachmentNetwork.IsHttpsDns(uri) ||
            uri.IdnHost != host || uri.AbsolutePath != "/" || !string.IsNullOrEmpty(uri.Query) || !TeamsAttachmentNetwork.UnderHost(host, "sharepoint.com"))
            throw new InvalidOperationException("File federation is unavailable.");
        try {
            AuthenticationResult result = await application.AcquireTokenForClient(["https://" + host + "/.default"])
                .WithTenantId(id.ToString("D")).ExecuteAsync(ct);
            return result.AccessToken;
        } catch (OperationCanceledException) { throw; }
        catch (Exception) { throw new InvalidOperationException("File federation acquisition failed."); }
    }
}
