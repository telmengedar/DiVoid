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

    /// <summary>Fetches one attached file from Slack and serves its complete bytes.</summary>
    /// <param name="messageId">The inbox message identifier.</param>
    /// <param name="index">The zero-based position among the attachments of the activity.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The untrusted file bytes.</returns>
    [HttpGet("attachments/{index:int}/content")]
    [ProducesResponseType(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    [ProducesResponseType(409)]
    [ProducesResponseType(413)]
    [ProducesResponseType(502)]
    public async Task<IActionResult> Content(long messageId, int index, CancellationToken ct) {
        SlackFileContent file = await inbox.OpenAttachmentAsync(User.GetDivoidUserId(), messageId, index, ct);
        Response.Headers.CacheControl = "no-store";
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers["X-Content-SHA256"] = file.Sha256;
        return File(file.Bytes, file.ContentType, file.Name);
    }
}
