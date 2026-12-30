using Backend.Auth;
using Backend.Models.Auth;
using Backend.Services.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Controllers.V1;

/// <summary>
/// creates enrollments and redeems their one-time tokens
/// </summary>
[Route("api/apikeys/enrollments")]
[ApiController]
public class EnrollmentController(IApiKeyService apiKeyService, UnverifiedCallerGate gate) : ControllerBase {
    readonly IApiKeyService apiKeyService = apiKeyService;
    readonly UnverifiedCallerGate gate = gate;

    /// <summary>
    /// creates an enrollment for a new user, or for an existing one if the caller is an admin
    /// </summary>
    /// <param name="parameters">user and permissions to enroll</param>
    /// <returns>created enrollment including the one-time token (returned once only)</returns>
    [HttpPost]
    [Authorize(Policy = "enroll")]
    [ProducesResponseType(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    public Task<EnrollmentDetails> CreateEnrollment([FromBody] EnrollmentParameters parameters) {
        if (User.Identity?.IsAuthenticated != true)
            return apiKeyService.CreateEnrollment(parameters, null, true);
        return apiKeyService.CreateEnrollment(parameters, User.GetDivoidUserId(), User.HasClaim("permission", "admin"));
    }

    /// <summary>
    /// redeems a one-time token, which needs no login, and makes the supplied key the only key of the user
    /// </summary>
    /// <param name="parameters">token and the new key</param>
    /// <returns>enrolled user, without any secret</returns>
    [HttpPost("redemptions")]
    [AllowAnonymous]
    [ProducesResponseType(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    public Task<RedemptionDetails> CreateRedemption([FromBody] RedemptionParameters parameters) =>
        gate.RunRedemptionAsync(() => apiKeyService.RedeemEnrollment(parameters), HttpContext.RequestAborted);
}
