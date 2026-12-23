using Backend.Auth;
using Backend.Models.Messages;
using Backend.Models.Slack;
using Backend.Services.ReplyChannels;
using Backend.Services.Slack;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.AspNetCore.Services.Formatters.DataStream;

namespace Backend.Controllers.V1;

/// <summary>Recipient metadata, free sends and the live lists of Slack.</summary>
[ApiController, Route("api/slack"), Authorize(Policy = "read")]
public sealed class SlackController(ISlackInboxService inbox, ISlackSendService sends, ISlackDirectoryService directory) : ControllerBase {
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

    /// <summary>Lists the conversations the bot is in, for allowed senders.</summary>
    /// <param name="count">The page size, 50 when absent and at most 500.</param>
    /// <param name="cursor">The <c>continue</c> value of a previous page.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>One page of conversations, without a total.</returns>
    [HttpGet("targets")]
    [ProducesResponseType(200, Type = typeof(SlackTargetPage))]
    [ProducesResponseType(400, Type = typeof(ErrorResponse))]
    [ProducesResponseType(401, Type = typeof(ErrorResponse))]
    [ProducesResponseType(403, Type = typeof(ErrorResponse))]
    [ProducesResponseType(429, Type = typeof(ErrorResponse))]
    [ProducesResponseType(500, Type = typeof(ErrorResponse))]
    [ProducesResponseType(502, Type = typeof(ErrorResponse))]
    public Task<SlackTargetPage> Targets([FromQuery] int? count, [FromQuery(Name = "continue")] string cursor, CancellationToken ct) =>
        directory.ListTargetsAsync(User.GetDivoidUserId(), count, cursor, ct);

    /// <summary>Lists the active people of the workspace, for allowed senders.</summary>
    /// <param name="count">The page size, 50 when absent and at most 500.</param>
    /// <param name="cursor">The <c>continue</c> value of a previous page.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>One page of people, without a total.</returns>
    [HttpGet("people")]
    [ProducesResponseType(200, Type = typeof(SlackPersonPage))]
    [ProducesResponseType(400, Type = typeof(ErrorResponse))]
    [ProducesResponseType(401, Type = typeof(ErrorResponse))]
    [ProducesResponseType(403, Type = typeof(ErrorResponse))]
    [ProducesResponseType(429, Type = typeof(ErrorResponse))]
    [ProducesResponseType(500, Type = typeof(ErrorResponse))]
    [ProducesResponseType(502, Type = typeof(ErrorResponse))]
    public Task<SlackPersonPage> People([FromQuery] int? count, [FromQuery(Name = "continue")] string cursor, CancellationToken ct) =>
        directory.ListPeopleAsync(User.GetDivoidUserId(), count, cursor, ct);

    /// <summary>Sends one message to a conversation or a person.</summary>
    /// <param name="request">The saved UUID, destination and payload.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The confirmed or previously accepted receipt.</returns>
    [HttpPost("messages"), Authorize(Policy = "write")]
    [ProducesResponseType(200, Type = typeof(SlackSendReceipt))]
    [ProducesResponseType(400, Type = typeof(ErrorResponse))]
    [ProducesResponseType(401, Type = typeof(ErrorResponse))]
    [ProducesResponseType(403, Type = typeof(ErrorResponse))]
    [ProducesResponseType(409, Type = typeof(ErrorResponse))]
    [ProducesResponseType(413, Type = typeof(ErrorResponse))]
    [ProducesResponseType(415, Type = typeof(ProblemDetails))]
    [ProducesResponseType(429, Type = typeof(ErrorResponse))]
    [ProducesResponseType(500, Type = typeof(ErrorResponse))]
    [ProducesResponseType(502, Type = typeof(ErrorResponse))]
    public Task<SlackSendReceipt> Send([FromBody] SlackSendRequest request, CancellationToken ct) =>
        sends.SendAsync(User.GetDivoidUserId(), request, ct);

    /// <summary>Stages the file of a later send without making it visible.</summary>
    /// <param name="sendId">The saved send UUID.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The description of the staged file.</returns>
    [HttpPut("messages/{sendId:guid}/file"), Authorize(Policy = "write"), StreamingMultipart, RequestSizeLimit(FileStageEnvelope.MaxRequestBytes)]
    [ProducesResponseType(200, Type = typeof(MessageFileDescriptor))]
    [ProducesResponseType(400, Type = typeof(ErrorResponse))]
    [ProducesResponseType(401, Type = typeof(ErrorResponse))]
    [ProducesResponseType(403, Type = typeof(ErrorResponse))]
    [ProducesResponseType(409, Type = typeof(ErrorResponse))]
    [ProducesResponseType(413, Type = typeof(ErrorResponse))]
    [ProducesResponseType(429, Type = typeof(ErrorResponse))]
    [ProducesResponseType(500, Type = typeof(ErrorResponse))]
    [ProducesResponseType(502, Type = typeof(ErrorResponse))]
    public Task<MessageFileDescriptor> Stage(Guid sendId, CancellationToken ct) {
        long caller = User.GetDivoidUserId();
        return FileStageEnvelope.ReadAsync(Request, (descriptor, bytes) => sends.StageFileAsync(caller, sendId, descriptor, bytes, ct), ct);
    }

    /// <summary>Reads the receipt of one of the caller's own sends.</summary>
    /// <param name="sendId">The saved send UUID.</param>
    /// <returns>The receipt.</returns>
    [HttpGet("messages/{sendId:guid}")]
    [ProducesResponseType(200, Type = typeof(SlackSendReceipt))]
    [ProducesResponseType(401, Type = typeof(ErrorResponse))]
    [ProducesResponseType(403, Type = typeof(ErrorResponse))]
    [ProducesResponseType(404, Type = typeof(ErrorResponse))]
    [ProducesResponseType(500, Type = typeof(ErrorResponse))]
    public Task<SlackSendReceipt> Receipt(Guid sendId) => sends.GetAsync(User.GetDivoidUserId(), sendId);
}
