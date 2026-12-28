using Backend.Auth;
using Backend.Models.Auth;
using Backend.Services.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Controllers.V1;

/// <summary>
/// releases the exchange of api keys
/// </summary>
[Route("api/apikeys/{keyId:length(12)}/releases")]
[ApiController]
public class ReleaseController(IApiKeyService apiKeyService) : ControllerBase {
    readonly IApiKeyService apiKeyService = apiKeyService;

    /// <summary>
    /// releases one exchange of a key of another user
    /// </summary>
    /// <param name="keyId">public key id of the key to be exchanged, the part before the dot</param>
    /// <returns>the release, its expiry and whose key it is</returns>
    [HttpPost]
    [Authorize(Policy = "enroll")]
    [ProducesResponseType(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    public Task<ReleaseDetails> CreateRelease(string keyId) =>
        apiKeyService.CreateRelease(keyId, User.Identity?.IsAuthenticated == true ? User.GetDivoidUserId() : null);
}
