using Backend.Auth;
using Backend.Models.ScriptRequests;
using Backend.Services.ScriptRequests;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Pooshit.AspNetCore.Services.Formatters.DataStream;

namespace Backend.Controllers.V1;

/// <summary>Takes and decides requests to run known scripts, to send free changes or to read or change a database.</summary>
[Route("api/script-requests")]
[ApiController]
public class ScriptRequestController(ILogger<ScriptRequestController> logger, IScriptRequestService requests) : ControllerBase {

    /// <summary>Asks to run a known script, to send a free change or to read or change a database.</summary>
    /// <param name="request">Script and parameters, or access and steps or query (with table and rows for a change), with reason and optional subject.</param>
    /// <returns>The waiting request with the path of its page.</returns>
    [HttpPost]
    [Authorize(Policy = "write")]
    [ProducesResponseType(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(409)]
    public Task<ScriptRequestDetails> Create([FromBody] ScriptRequestParameters request) {
        long callerId = User.GetDivoidUserId();
        logger.LogInformation("event=script-request.create requester={CallerId}", callerId);
        return requests.CreateAsync(callerId, request);
    }

    /// <summary>Lists script requests.</summary>
    /// <param name="filter">States, paging and sorting.</param>
    /// <returns>The page of requests.</returns>
    [HttpGet]
    [Authorize(Policy = "read")]
    [ProducesResponseType(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    public AsyncPageResponseWriter<ScriptRequestDetails> List([FromQuery] ScriptRequestFilter filter) => requests.List(User, filter);

    /// <summary>Gets one script request.</summary>
    /// <param name="id">The identifier.</param>
    /// <returns>The request.</returns>
    [HttpGet("{id:long}")]
    [Authorize(Policy = "read")]
    [ProducesResponseType(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    public Task<ScriptRequestDetails> Get(long id) => requests.GetAsync(User, id);

    /// <summary>Says Yes to a waiting request and starts it; only a browser login on the release list may.</summary>
    /// <param name="id">The identifier.</param>
    /// <param name="approval">The checksum of a free change or of a request with files, no body otherwise.</param>
    /// <returns>The running request.</returns>
    [HttpPost("{id:long}/approval")]
    [Authorize]
    [ProducesResponseType(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    [ProducesResponseType(409)]
    public Task<ScriptRequestDetails> Approve(long id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ScriptApproval approval = null) {
        logger.LogInformation("event=script-request.approve id={Id}", id);
        return requests.ApproveAsync(User, id, approval?.Checksum);
    }

    /// <summary>Says No to a waiting request; only a browser login on the release list may.</summary>
    /// <param name="id">The identifier.</param>
    /// <param name="refusal">The optional reason.</param>
    /// <returns>The refused request.</returns>
    [HttpPost("{id:long}/refusal")]
    [Authorize]
    [ProducesResponseType(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    [ProducesResponseType(409)]
    public Task<ScriptRequestDetails> Refuse(long id, [FromBody] ScriptRefusal refusal) {
        logger.LogInformation("event=script-request.refuse id={Id}", id);
        return requests.RefuseAsync(User, id, refusal.Reason);
    }

    /// <summary>Takes a waiting request back; only its requester may.</summary>
    /// <param name="id">The identifier.</param>
    /// <returns>The withdrawn request.</returns>
    [HttpPost("{id:long}/withdrawal")]
    [Authorize(Policy = "write")]
    [ProducesResponseType(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    [ProducesResponseType(409)]
    public Task<ScriptRequestDetails> Withdraw(long id) {
        long callerId = User.GetDivoidUserId();
        logger.LogInformation("event=script-request.withdraw id={Id} requester={CallerId}", id, callerId);
        return requests.WithdrawAsync(callerId, id);
    }

    /// <summary>Removes the stored result of a request which does not run; only a browser login on the release list may.</summary>
    /// <param name="id">The identifier.</param>
    /// <returns>The request without its result.</returns>
    [HttpDelete("{id:long}/output")]
    [Authorize]
    [ProducesResponseType(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    [ProducesResponseType(409)]
    public Task<ScriptRequestDetails> EmptyOutput(long id) {
        logger.LogInformation("event=script-request.output.empty id={Id}", id);
        return requests.EmptyOutputAsync(User, id);
    }
}
