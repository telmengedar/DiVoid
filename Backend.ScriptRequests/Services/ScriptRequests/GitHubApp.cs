using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using System.Text;
using Backend.Models.ScriptRequests;
using Microsoft.IdentityModel.Tokens;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.Services.ScriptRequests;

/// <inheritdoc />
/// <param name="options">The app id and its private key.</param>
/// <param name="addresses">Where GitHub is reached.</param>
/// <param name="http">The transport without redirects.</param>
public sealed class GitHubApp(ScriptRequestOptions options, GitHubAddresses addresses, IHttpService http) : IGitHubApp {

    /// <summary>The name of the HTTP client.</summary>
    public const string ClientName = "ScriptRequestsGitHub";

    /// <inheritdoc />
    public bool Configured => !string.IsNullOrWhiteSpace(options.GitHubAppId) && !string.IsNullOrWhiteSpace(options.GitHubPrivateKey);

    /// <inheritdoc />
    public async Task<ScriptCheckout> CheckoutAsync(string repository, GitHubWorkflowsRight workflows, CancellationToken ct) {
        string[] parts = repository.Split('/');
        string app = AppToken();
        Dictionary<string, object> installation = await SendAsync(HttpMethod.Get,
            Rest.Path(addresses.Api, "repos", parts[0], parts[1], "installation"), app, null, ct);
        Dictionary<string, object> permissions = new() { ["contents"] = "write" };
        if (workflows == GitHubWorkflowsRight.Required || workflows == GitHubWorkflowsRight.IfGranted && HoldsWorkflows(installation))
            permissions["workflows"] = "write";
        Dictionary<string, object> access = await SendAsync(HttpMethod.Post,
            Rest.Path(addresses.Api, "app", "installations", installation["id"], "access_tokens"), app,
            Json.WriteString(new Dictionary<string, object> {
                ["repositories"] = new[] { parts[1] },
                ["permissions"] = permissions
            }), ct);
        return new(Rest.Path(addresses.Git, parts[0], parts[1] + ".git"), (string)access["token"]);
    }

    /// <inheritdoc />
    public Task RevokeAsync(ScriptCheckout checkout, CancellationToken ct) =>
        SendAsync(HttpMethod.Delete, Rest.Path(addresses.Api, "installation", "token"), checkout.Token, null, ct);

    static bool HoldsWorkflows(Dictionary<string, object> installation) =>
        installation.TryGetValue("permissions", out object granted) && granted is IDictionary<string, object> held &&
        held.TryGetValue("workflows", out object level) && level is "write";

    string AppToken() {
        using RSA rsa = RSA.Create();
        rsa.ImportFromPem(options.GitHubPrivateKey);
        DateTime now = DateTime.UtcNow;
        SigningCredentials credentials = new(new RsaSecurityKey(rsa), SecurityAlgorithms.RsaSha256) {
            CryptoProviderFactory = new CryptoProviderFactory { CacheSignatureProviders = false }
        };
        JwtSecurityToken token = new(options.GitHubAppId, expires: now.AddMinutes(9), signingCredentials: credentials);
        token.Payload["iat"] = EpochTime.GetIntDate(now.AddMinutes(-1));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    async Task<Dictionary<string, object>> SendAsync(HttpMethod method, string address, string token, string body, CancellationToken ct) {
        using HttpRequestMessage request = new(method, address);
        request.Headers.Authorization = new("Bearer", token);
        request.Headers.Accept.Add(new("application/vnd.github+json"));
        request.Headers.UserAgent.Add(new("DiVoid", null));
        if (body != null)
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await http.Send<HttpResponseMessage>(request, new HttpOptions { FollowRedirects = false }).WaitAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"GitHub answered {(int)response.StatusCode} to {method} {request.RequestUri!.AbsolutePath}");

        string answer = await response.Content.ReadAsStringAsync(ct);
        return answer.Length == 0 ? null : Json.Read<Dictionary<string, object>>(answer);
    }
}
