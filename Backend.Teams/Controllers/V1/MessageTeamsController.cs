using Backend.Auth;
using Backend.Models.Messages;
using Backend.Services.Teams;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Controllers.V1;

/// <summary>Original-recipient retained Teams content and attachment descriptors.</summary>
[ApiController, Route("api/messages/{messageId:long}/teams"), Authorize(Policy = "read")]
public sealed class MessageTeamsController(ITeamsActivityService activities) : ControllerBase {
    /// <summary>Reads untrusted supplied content with private capability omissions disclosed.</summary>
    /// <param name="messageId">The owning inbox observation identifier.</param>
    /// <returns>The recipient content view, never exact private raw bytes.</returns>
    [HttpGet("activity")]
    public Task<TeamsActivityDetails> Activity(long messageId) => activities.GetActivityAsync(User.GetDivoidUserId(), messageId);

    /// <summary>Reads one attachment descriptor without fetching its bytes.</summary>
    /// <param name="messageId">The owning inbox observation identifier.</param>
    /// <param name="index">The original zero-based native index.</param>
    /// <returns>The supplied descriptor and explicit byte availability.</returns>
    [HttpGet("attachments/{index:int}")]
    public Task<TeamsAttachmentMetadata> Attachment(long messageId, int index) => activities.GetAttachmentAsync(User.GetDivoidUserId(), messageId, index);

    /// <summary>Streams only atomically completed, retained private file bytes.</summary>
    /// <param name="messageId">The parent observation.</param>
    /// <param name="index">The original native index.</param>
    /// <returns>Complete bytes or an explicit capture outcome.</returns>
    [HttpGet("attachments/{index:int}/content")]
    public async Task<IActionResult> Content(long messageId, int index) {
        long caller = User.GetDivoidUserId();
        TeamsAttachmentMetadata metadata = await activities.GetAttachmentAsync(caller, messageId, index);
        Response.Headers.CacheControl = "no-store";
        Response.Headers.XContentTypeOptions = "nosniff";
        if (metadata.Availability is "pending" or "capturing") {
            Response.Headers.RetryAfter = "1";
            return StatusCode(202, metadata);
        }
        if (metadata.Availability != "captured") return Conflict(metadata);
        Stream stream = await activities.OpenAttachmentAsync(caller, messageId, index);
        Response.ContentLength = metadata.Size;
        Response.Headers["X-Content-SHA256"] = metadata.Sha256;
        return File(stream, metadata.DownloadContentType, metadata.DownloadName);
    }
}
