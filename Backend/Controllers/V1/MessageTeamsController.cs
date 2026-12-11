using Backend.Auth;
using Backend.Models.Messages;
using Backend.Services.Teams;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Controllers.V1;

/// <summary>Original-recipient retained Teams content and attachment descriptors.</summary>
[ApiController, Route("api/messages/{messageId:long}/teams"), Authorize(Policy = "read")]
public sealed class MessageTeamsController(TeamsMessageService teams) : ControllerBase {
    /// <summary>Reads untrusted supplied content with private capability omissions disclosed.</summary>
    /// <param name="messageId">The owning inbox observation identifier.</param>
    /// <returns>The recipient content view, never exact private raw bytes.</returns>
    [HttpGet("activity")]
    public Task<TeamsActivityDetails> Activity(long messageId) => teams.GetActivityAsync(User.GetDivoidUserId(), messageId);

    /// <summary>Reads one attachment descriptor without fetching its bytes.</summary>
    /// <param name="messageId">The owning inbox observation identifier.</param>
    /// <param name="index">The original zero-based native index.</param>
    /// <returns>The supplied descriptor and explicit byte availability.</returns>
    [HttpGet("attachments/{index:int}")]
    public Task<TeamsAttachmentMetadata> Attachment(long messageId, int index) => teams.GetAttachmentAsync(User.GetDivoidUserId(), messageId, index);
}
