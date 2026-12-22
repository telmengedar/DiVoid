using Backend.Models.Messages;

namespace Backend.Services.ReplyChannels;

/// <summary>A channel which delivered inbox messages and answers them on behalf of their recipient.</summary>
public interface IMessageReplyChannel {
    /// <summary>Tells whether this channel delivered the message and the caller may still answer it.</summary>
    /// <param name="callerId">The authenticated DiVoid user.</param>
    /// <param name="messageId">The inbox identifier.</param>
    /// <returns>Whether the other operations apply to this message and caller.</returns>
    Task<bool> ClaimsAsync(long callerId, long messageId);

    /// <summary>Reads one existing logical reply without creating or resetting it.</summary>
    /// <param name="callerId">The authenticated original recipient.</param>
    /// <param name="messageId">The claimed inbox identifier.</param>
    /// <param name="replyId">The saved logical-message UUID.</param>
    /// <returns>The safe receipt for this UUID.</returns>
    Task<MessageReplyDetails> GetReplyAsync(long callerId, long messageId, Guid replyId);

    /// <summary>Attempts one logical reply, at most once per UUID and payload.</summary>
    /// <param name="callerId">The authenticated original recipient.</param>
    /// <param name="messageId">The claimed inbox identifier.</param>
    /// <param name="replyId">The caller's saved logical-reply UUID.</param>
    /// <param name="reply">The exact requested payload.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>The confirmed or previously accepted receipt.</returns>
    Task<MessageReplyDetails> SendReplyAsync(long callerId, long messageId, Guid replyId, MessageReplyBody reply, CancellationToken cancellationToken);

    /// <summary>Stages the exact bytes of a later file reply.</summary>
    /// <param name="callerId">The authenticated original recipient.</param>
    /// <param name="messageId">The claimed inbox identifier.</param>
    /// <param name="replyId">The saved nonzero reply UUID.</param>
    /// <param name="descriptor">The declared file identity.</param>
    /// <param name="bytes">The unread file bytes.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>The safe stage receipt of the channel.</returns>
    Task<MessageFileDescriptor> StageFileAsync(long callerId, long messageId, Guid replyId, MessageFileDescriptor descriptor, Stream bytes, CancellationToken cancellationToken);
}
