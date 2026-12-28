using System.Security.Claims;
using Backend.Auth;
using Backend.Errors.Exceptions;
using Backend.Models.Auth;
using Backend.Services.Auth;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Controllers.V1;

/// <summary>
/// exchanges the api key which makes the call
/// </summary>
[Route("api/apikeys/me/exchanges")]
[ApiController]
public class ExchangeController(IApiKeyService apiKeyService) : ControllerBase {
    readonly IApiKeyService apiKeyService = apiKeyService;

    /// <summary>
    /// replaces the api key of the caller with the supplied one, keeping user, permissions and expiry
    /// </summary>
    /// <param name="parameters">the new key and the release for the calling one</param>
    /// <returns>user and permissions of the exchanged key, without any secret</returns>
    [HttpPost]
    [ProducesResponseType(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    public Task<RedemptionDetails> CreateExchange([FromBody] ExchangeParameters parameters) {
        ClaimsIdentity identity = User.Identities.FirstOrDefault(candidate => candidate.IsAuthenticated && candidate.AuthenticationType == ApiKeyAuthenticationHandler.SchemeName);
        if (identity == null)
            throw new AuthenticationFailedException("An authenticated API key is required for an exchange.");
        long apiKeyId = long.Parse(identity.FindFirst("divoid.api_key_id").Value);
        return apiKeyService.ExchangeKey(apiKeyId, identity.FindFirst("divoid.api_key_public_id").Value, parameters);
    }
}
