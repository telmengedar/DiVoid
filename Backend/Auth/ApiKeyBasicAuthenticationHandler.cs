using System.Text;
using System.Text.Encodings.Web;
using Backend.Errors.Exceptions;
using Backend.Services.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Backend.Auth;

/// <summary>
/// validates API keys supplied as the password of basic authentication, for callers which cannot send a Bearer token
/// </summary>
public class ApiKeyBasicAuthenticationHandler : ApiKeyAuthenticationHandler {
    const string Prefix = "Basic ";

    /// <summary>
    /// name of the authentication scheme
    /// </summary>
    public const string BasicSchemeName = "ApiKeyBasic";

    /// <summary>
    /// creates a new <see cref="ApiKeyBasicAuthenticationHandler"/>
    /// </summary>
    /// <param name="options">options of the scheme</param>
    /// <param name="loggerFactory">access to logging</param>
    /// <param name="encoder">url encoder</param>
    /// <param name="apiKeyService">checks the presented key</param>
    /// <param name="gate">limits how many keys are checked at once</param>
    public ApiKeyBasicAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory loggerFactory,
        UrlEncoder encoder,
        IApiKeyService apiKeyService,
        UnverifiedCallerGate gate)
        : base(options, loggerFactory, encoder, apiKeyService, gate) {
    }

    /// <inheritdoc />
    protected override string ReadKey() {
        string header = Request.Headers.Authorization;
        if (string.IsNullOrEmpty(header))
            return null;

        if (header.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) {
            byte[] decoded = new byte[header.Length];
            if (Convert.TryFromBase64String(header[Prefix.Length..].Trim(), decoded, out int length)) {
                string credentials = Encoding.UTF8.GetString(decoded, 0, length);
                int colon = credentials.IndexOf(':');
                if (colon >= 0 && colon < credentials.Length - 1 && !credentials.Contains('\0'))
                    return credentials[(colon + 1)..];
            }
        }

        Logger.LogWarning("event=auth.failed reason=malformed_basic path={Path} clientIp={ClientIp}",
            Request.Path, Request.HttpContext.Connection.RemoteIpAddress);
        return null;
    }

    /// <inheritdoc />
    protected override Task HandleChallengeAsync(AuthenticationProperties properties) {
        string detail = Context.Items["divoid.auth.failure_reason"] is string reason
            ? MapApiKeyFailureToDetail(reason)
            : "Basic authentication with an API key as password is required";
        throw new AuthenticationFailedException(detail, "Basic realm=\"DiVoid\"");
    }

    /// <inheritdoc />
    protected override Task HandleForbiddenAsync(AuthenticationProperties properties) {
        Logger.LogWarning("event=auth.failed reason=missing_permission path={Path} apiKeyId={ApiKeyId}",
            Request.Path, Context.User.FindFirst("divoid.api_key_id")?.Value);
        return base.HandleForbiddenAsync(properties);
    }
}
