using Backend.Auth;
using Backend.Models.Auth;
using Backend.Services.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Controllers.V1;

/// <summary>
/// releases the exchange of api keys
/// </summary>
[Route("api/apikeys/releases")]
[ApiController]
public class ReleaseController(IApiKeyService apiKeyService) : ControllerBase {
    readonly IApiKeyService apiKeyService = apiKeyService;

    /// <summary>
    /// releases one exchange of a key of another user
    /// </summary>
    /// <param name="parameters">key id of the key to be exchanged</param>
    /// <returns>the release, its expiry and whose key it is</returns>
    [HttpPost]
    [Authorize(Policy = "enroll")]
    [ProducesResponseType(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    public Task<ReleaseDetails> CreateRelease([FromBody] ReleaseParameters parameters) =>
        apiKeyService.CreateRelease(parameters, User.Identity?.IsAuthenticated == true ? User.GetDivoidUserId() : null);
}
