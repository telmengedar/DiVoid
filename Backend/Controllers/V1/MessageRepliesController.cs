using Backend.Auth;
using Backend.Models.Messages;
using Backend.Services.ReplyChannels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.AspNetCore.Services.Errors.Exceptions;

namespace Backend.Controllers.V1;

/// <summary>Independently idempotent replies, answered by the channel which delivered the message.</summary>
/// <param name="channels">The reply channels of the composed modules.</param>
[ApiController, Route("api/messages/{messageId:long}/replies")]
public sealed class MessageRepliesController(IEnumerable<IMessageReplyChannel> channels) : ControllerBase {
    /// <summary>Reads one original-recipient-authorized logical reply receipt.</summary>
    /// <param name="messageId">The original inbox identifier.</param>
    /// <param name="replyId">The saved logical-message UUID.</param>
    /// <returns>The safe receipt, without private origin fields.</returns>
    [HttpGet("{replyId}"), Authorize(Policy = "read")]
    [ProducesResponseType(200, Type = typeof(MessageReplyDetails))]
    [ProducesResponseType(400, Type = typeof(ErrorResponse))]
    [ProducesResponseType(401, Type = typeof(ErrorResponse))]
    [ProducesResponseType(403, Type = typeof(ErrorResponse))]
    [ProducesResponseType(404, Type = typeof(ErrorResponse))]
    [ProducesResponseType(500, Type = typeof(ErrorResponse))]
    public async Task<MessageReplyDetails> Get(long messageId, string replyId) {
        long caller = User.GetDivoidUserId();
        Guid id = ParseId(replyId);
        IMessageReplyChannel channel = await Channel(caller, messageId);
        return await channel.GetReplyAsync(caller, messageId, id);
    }

    /// <summary>Attempts one explicit logical response to the saved original conversation.</summary>
    /// <param name="messageId">The original inbox identifier.</param>
    /// <param name="reply">The saved UUID and exact payload.</param>
    /// <param name="cancellationToken">The requesting caller's cancellation.</param>
    /// <returns>The confirmed or previously accepted receipt.</returns>
    [HttpPost, Authorize(Policy = "write")]
    [ProducesResponseType(200, Type = typeof(MessageReplyDetails))]
    [ProducesResponseType(400, Type = typeof(ErrorResponse))]
    [ProducesResponseType(401, Type = typeof(ErrorResponse))]
    [ProducesResponseType(403, Type = typeof(ErrorResponse))]
    [ProducesResponseType(404, Type = typeof(ErrorResponse))]
    [ProducesResponseType(409, Type = typeof(ErrorResponse))]
    [ProducesResponseType(413, Type = typeof(ErrorResponse))]
    [ProducesResponseType(415, Type = typeof(ProblemDetails))]
    [ProducesResponseType(429, Type = typeof(ErrorResponse))]
    [ProducesResponseType(500, Type = typeof(ErrorResponse))]
    [ProducesResponseType(502, Type = typeof(ErrorResponse))]
    public async Task<MessageReplyDetails> Create(long messageId, [FromBody] MessageReplyRequest reply, CancellationToken cancellationToken) {
        ArgumentNullException.ThrowIfNull(reply);
        long caller = User.GetDivoidUserId();
        Guid id = ParseId(reply.ReplyId);
        IMessageReplyChannel channel = await Channel(caller, messageId);
        return await channel.SendReplyAsync(caller, messageId, id, reply, cancellationToken);
    }

    /// <summary>Stages a UUID reply payload under original-recipient authority.</summary>
    /// <param name="messageId">The original replyable inbox identifier.</param>
    /// <param name="replyId">The saved nonzero reply UUID.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>The safe stage receipt without native effects.</returns>
    [HttpPut("{replyId:guid}/file"), Authorize(Policy = "write"), StreamingMultipart, RequestSizeLimit(FileStageEnvelope.MaxRequestBytes)]
    [ProducesResponseType(200, Type = typeof(MessageFileDescriptor))]
    [ProducesResponseType(400, Type = typeof(ErrorResponse))]
    [ProducesResponseType(401, Type = typeof(ErrorResponse))]
    [ProducesResponseType(403, Type = typeof(ErrorResponse))]
    [ProducesResponseType(404, Type = typeof(ErrorResponse))]
    [ProducesResponseType(409, Type = typeof(ErrorResponse))]
    [ProducesResponseType(413, Type = typeof(ErrorResponse))]
    [ProducesResponseType(429, Type = typeof(ErrorResponse))]
    [ProducesResponseType(500, Type = typeof(ErrorResponse))]
    [ProducesResponseType(502, Type = typeof(ErrorResponse))]
    public async Task<MessageFileDescriptor> Stage(long messageId, Guid replyId, CancellationToken cancellationToken) {
        long caller = User.GetDivoidUserId();
        if (replyId == Guid.Empty)
            throw new ArgumentException("replyId must be a nonzero UUID.", nameof(replyId));
        IMessageReplyChannel channel = await Channel(caller, messageId);
        return await FileStageEnvelope.ReadAsync(Request,
            (descriptor, bytes) => channel.StageFileAsync(caller, messageId, replyId, descriptor, bytes, cancellationToken), cancellationToken);
    }

    async Task<IMessageReplyChannel> Channel(long caller, long messageId) {
        foreach (IMessageReplyChannel channel in channels)
            if (await channel.ClaimsAsync(caller, messageId))
                return channel;
        throw new NotFoundException<Message>(messageId);
    }

    static Guid ParseId(string value) => Guid.TryParse(value, out Guid id) && id != Guid.Empty
        ? id : throw new ArgumentException("replyId must be a nonzero UUID.", nameof(value));
}
