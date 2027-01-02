using System;
using System.Linq;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Threading.Tasks;
using Backend.Errors.Exceptions;
using Backend.Services.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Pooshit.AspNetCore.Services.Errors.Exceptions;

namespace Backend.Auth;

/// <summary>
/// authentication handler that validates API keys, supplied as Bearer tokens unless a derived scheme reads them elsewhere
/// </summary>
public class ApiKeyAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions> {
    readonly IApiKeyService apiKeyService;
    readonly ILogger<ApiKeyAuthenticationHandler> logger;
    readonly UnverifiedCallerGate gate;

    /// <summary>
    /// name of the custom authentication scheme
    /// </summary>
    public const string SchemeName = "ApiKey";

    public ApiKeyAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory loggerFactory,
        UrlEncoder encoder,
        IApiKeyService apiKeyService,
        UnverifiedCallerGate gate)
        : base(options, loggerFactory, encoder) {
        this.apiKeyService = apiKeyService;
        this.gate = gate;
        this.logger = loggerFactory.CreateLogger<ApiKeyAuthenticationHandler>();
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync() {
        string key = ReadKey();
        if (key == null)
            return AuthenticateResult.NoResult();

        try {
            Models.Auth.ApiKeyDetails details = await gate.RunAsync(() => apiKeyService.GetApiKey(key), Context.RequestAborted);
            if (details.Permissions?.Contains("message") == true && !IsOpenToMessageKeys(Context.GetEndpoint())) {
                logger.LogWarning("event=auth.failed reason=message_key_route path={Path} apiKeyId={ApiKeyId}", Request.Path, details.Id);
                throw new AuthorizationFailedException("A key with the message permission only sends, lists, reads and deletes messages");
            }

            ClaimsIdentity identity = new(SchemeName);
            // NameIdentifier carries the underlying-scheme principal id (the API-key's owning user id).
            // divoid.user_id is the same value here but is the scheme-agnostic claim all consumers
            // should use to read the DiVoid row id.
            string userIdString = details.UserId?.ToString() ?? "0";
            identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, userIdString));
            identity.AddClaim(new Claim("divoid.user_id", userIdString));
            identity.AddClaim(new Claim("divoid.api_key_id", details.Id.ToString()));
            identity.AddClaim(new Claim("divoid.api_key_public_id", details.KeyId));
            foreach (string permission in details.Permissions ?? [])
                identity.AddClaim(new Claim("permission", permission));

            ClaimsPrincipal principal = new(identity);
            AuthenticationTicket ticket = new(principal, SchemeName);
            return AuthenticateResult.Success(ticket);
        } catch (InvalidOperationException ex) when (ex.Message is "disabled_key" or "expired" or "disabled_user") {
            string reason = ex.Message;
            logger.LogWarning("event=auth.failed reason={Reason} path={Path} clientIp={ClientIp}",
                reason, Request.Path, Request.HttpContext.Connection.RemoteIpAddress);
            Context.Items["divoid.auth.failure_reason"] = reason;
            return AuthenticateResult.Fail(reason);
        } catch (NotFoundException<Models.Auth.ApiKey>) {
            logger.LogWarning("event=auth.failed reason=invalid_key path={Path} clientIp={ClientIp}",
                Request.Path, Request.HttpContext.Connection.RemoteIpAddress);
            Context.Items["divoid.auth.failure_reason"] = "invalid_key";
            return AuthenticateResult.Fail("invalid api key");
        } catch (Exception ex) when (ex is not CallerGoneException and not AuthorizationFailedException) {
            logger.LogWarning(ex, "event=auth.failed reason=lookup_failed path={Path}", Request.Path);
            throw new AuthenticationUnavailableException("The API key could not be checked, try again later");
        }
    }

    static bool IsOpenToMessageKeys(Microsoft.AspNetCore.Http.Endpoint endpoint) =>
        endpoint?.Metadata.GetMetadata<MessageKeyRouteAttribute>() != null || endpoint?.Metadata.GetMetadata<IAllowAnonymous>() != null;

    /// <summary>
    /// reads the API key the request presents to this scheme
    /// </summary>
    /// <returns>the presented key, null when the request presents none</returns>
    protected virtual string ReadKey() {
        string authHeader = Request.Headers["Authorization"];
        if (string.IsNullOrEmpty(authHeader))
            return null;

        string key = authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? authHeader.Substring("Bearer ".Length).Trim()
            : "";
        if (string.IsNullOrEmpty(key)) {
            logger.LogWarning("event=auth.failed reason=missing_header path={Path}", Request.Path);
            return null;
        }

        return key.Count(c => c == '.') == 2 ? null : key;
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties) {
        // Throwing here propagates through AuthorizationMiddleware up to ErrorHandlerMiddleware.
        // ErrorHandlerMiddleware produces the canonical { code, text } body at HTTP 401 with
        // a WWW-Authenticate: Bearer header (set by AuthenticationFailedExceptionHandler).
        throw new AuthenticationFailedException(ResolveApiKeyFailureDetail());
    }

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties) {
        throw new AuthorizationFailedException(BuildForbiddenDetail());
    }

    string ResolveApiKeyFailureDetail() {
        // Check for a missing or malformed Authorization header first (these cases
        // never reach HandleAuthenticateAsync, so no failure_reason is stored).
        string authHeader = Request.Headers["Authorization"];
        if (string.IsNullOrEmpty(authHeader))
            return "Authorization header missing";
        if (!authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return "Authorization header must use Bearer scheme";

        // Failure reason was stashed by HandleAuthenticateAsync.
        string reason = Context.Items["divoid.auth.failure_reason"] as string ?? "invalid_key";
        return MapApiKeyFailureToDetail(reason);
    }

    string BuildForbiddenDetail() {
        // Walk the endpoint metadata to find the first named policy (PermissionRequirement name).
        Microsoft.AspNetCore.Http.Endpoint endpoint = Context.GetEndpoint();
        if (endpoint != null) {
            IAuthorizeData[] authorizeData = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().ToArray();
            if (authorizeData.Length > 0) {
                string policyName = authorizeData[0].Policy;
                if (!string.IsNullOrEmpty(policyName))
                    return $"Caller lacks required permission '{policyName}'";
            }
        }

        return "Caller lacks required permission";
    }

    /// <summary>
    /// describes a refused key to the caller
    /// </summary>
    /// <param name="reason">reason the key was refused</param>
    /// <returns>text of the error response</returns>
    protected static string MapApiKeyFailureToDetail(string reason) => reason switch {
        "disabled_key"  => "API key is disabled",
        "expired"       => "API key has expired",
        "disabled_user" => "DiVoid account is disabled",
        _               => "API key not recognised"
    };
}
