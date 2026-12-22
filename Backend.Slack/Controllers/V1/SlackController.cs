using Backend.Auth;
using Backend.Models.Slack;
using Backend.Services.Slack;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.AspNetCore.Services.Formatters.DataStream;

namespace Backend.Controllers.V1;

/// <summary>Recipient-scoped metadata of delivered Slack messages.</summary>
[ApiController, Route("api/slack"), Authorize(Policy = "read")]
public sealed class SlackController(ISlackInboxService inbox) : ControllerBase {
    /// <summary>Lists the Slack metadata of the caller's own inbox messages among the requested ids.</summary>
    /// <param name="messageId">The requested inbox message identifiers, at most 500.</param>
    /// <param name="filter">Public fields, sort and paging controls.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The recipient-scoped page; ids of other recipients or non-Slack messages are absent.</returns>
    [HttpGet("inbox-messages")]
    [ProducesResponseType(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    public Task<AsyncPageResponseWriter<SlackInboxMessageDetails>> InboxMessages([FromQuery] long[] messageId, [FromQuery] ListFilter filter, CancellationToken ct) =>
        inbox.ListAsync(User.GetDivoidUserId(), messageId, filter, ct);
}
