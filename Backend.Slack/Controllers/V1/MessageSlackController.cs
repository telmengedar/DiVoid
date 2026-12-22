using Backend.Auth;
using Backend.Models.Slack;
using Backend.Services.Slack;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Controllers.V1;

/// <summary>Original-recipient retained Slack content.</summary>
[ApiController, Route("api/messages/{messageId:long}/slack"), Authorize(Policy = "read")]
public sealed class MessageSlackController(ISlackInboxService inbox) : ControllerBase {
    /// <summary>Reads the untrusted content of one delivered message.</summary>
    /// <param name="messageId">The inbox message identifier.</param>
    /// <returns>The retained content and attachment descriptions.</returns>
    [HttpGet("activity")]
    [ProducesResponseType(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    public Task<SlackActivityDetails> Activity(long messageId) => inbox.GetActivityAsync(User.GetDivoidUserId(), messageId);
}
