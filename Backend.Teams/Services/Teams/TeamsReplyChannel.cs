using Backend.Models.Messages;
using Backend.Services.ReplyChannels;

namespace Backend.Services.Teams;

/// <summary>Answers the inbox messages which Teams delivered.</summary>
/// <param name="replies">The retained-origin replies.</param>
/// <param name="files">The staged file replies.</param>
public sealed class TeamsReplyChannel(ITeamsReplyService replies, ITeamsFileTransferService files) : IMessageReplyChannel {
    /// <inheritdoc />
    public Task<bool> ClaimsAsync(long callerId, long messageId) => replies.HoldsOriginAsync(callerId, messageId);

    /// <inheritdoc />
    public Task<MessageReplyDetails> GetReplyAsync(long callerId, long messageId, Guid replyId) => replies.GetReplyAsync(callerId, messageId, replyId);

    /// <inheritdoc />
    public Task<MessageReplyDetails> SendReplyAsync(long callerId, long messageId, Guid replyId, MessageReplyBody reply, CancellationToken cancellationToken) =>
        reply.Format == "file"
            ? files.ReplyFileAsync(callerId, messageId, replyId, reply, cancellationToken)
            : replies.CreateReplyAsync(callerId, messageId, replyId, reply, cancellationToken);

    /// <inheritdoc />
    public async Task<MessageFileDescriptor> StageFileAsync(long callerId, long messageId, Guid replyId, MessageFileDescriptor descriptor, Stream bytes, CancellationToken cancellationToken) =>
        await files.StageFileAsync(callerId, messageId, replyId, descriptor, bytes, cancellationToken);
}
