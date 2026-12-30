using Backend.Auth;
using Backend.Models.Onboarding;
using Backend.Services.Onboarding;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace Backend.Controllers.V1;

/// <summary>
/// serves the onboarding page and lets admins choose its node
/// </summary>
[Route("api/onboarding")]
[ApiController]
public class OnboardingController(ILogger<OnboardingController> logger, IOnboardingService onboardingService, UnverifiedCallerGate gate) : ControllerBase {
    const string FetchDestination = "Sec-Fetch-Dest";

    readonly ILogger<OnboardingController> logger = logger;
    readonly IOnboardingService onboardingService = onboardingService;
    readonly UnverifiedCallerGate gate = gate;

    /// <summary>
    /// reads the onboarding page, which needs no login
    /// </summary>
    /// <returns>markdown text of the page, or for a browser's page load a redirect to the site root</returns>
    [HttpGet]
    [AllowAnonymous]
    [ProducesResponseType(200)]
    [ProducesResponseType(302)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> GetPage() {
        Response.Headers.Append(HeaderNames.Vary, FetchDestination);
        if (Request.Headers[FetchDestination] == "document")
            return Redirect("/");

        return File(await gate.RunAsync(onboardingService.GetPage, HttpContext.RequestAborted), "text/markdown; charset=utf-8");
    }

    /// <summary>
    /// chooses the node whose content is the onboarding page
    /// </summary>
    /// <param name="parameters">the node to serve</param>
    [HttpPut]
    [Authorize(Policy = "admin")]
    [ProducesResponseType(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    public Task SetPageNode([FromBody] OnboardingParameters parameters) {
        logger.LogInformation("Setting onboarding node to {NodeId}", parameters.NodeId);
        return onboardingService.SetPageNode(parameters.NodeId);
    }
}
