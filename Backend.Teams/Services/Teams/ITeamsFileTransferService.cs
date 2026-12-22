using Backend.Models.Messages;
using Backend.Models.Teams;
using Microsoft.Teams.Apps.Schema;
using Microsoft.Teams.Apps;

namespace Backend.Services.Teams;

/// <summary>Stages outbound files and runs their claimed native stages; uncertain writes are never retried.</summary>
public interface ITeamsFileTransferService {
    /// <summary>Checks ordinary initiating authority before a multipart body is read.</summary>
    /// <param name="callerId">The authenticated initiating caller.</param>
    /// <param name="messageId">Zero for free sends, otherwise the original replyable origin.</param>
    /// <param name="operationId">The caller-persisted logical UUID.</param>
    /// <returns>The current ordinary authority check.</returns>
    Task AuthorizeFileStageAsync(long callerId, long messageId, Guid operationId);

    /// <summary>Streams, measures and atomically publishes one immutable outbound payload.</summary>
    /// <param name="callerId">The authenticated initiating caller.</param>
    /// <param name="messageId">Zero for free sends, otherwise the original replyable origin.</param>
    /// <param name="operationId">The caller-persisted logical UUID.</param>
    /// <param name="descriptor">The exact claimed filename, MIME, size and digest.</param>
    /// <param name="bytes">The bounded binary part, never base64 JSON.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The safe stage receipt without a native effect.</returns>
    Task<TeamsFileReceipt> StageFileAsync(long callerId, long messageId, Guid operationId, MessageFileDescriptor descriptor, Stream bytes, CancellationToken ct);

    /// <summary>Claims a staged file for one known personal target.</summary>
    /// <param name="caller">The authenticated sender.</param>
    /// <param name="request">The destination and staged descriptor.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The send receipt.</returns>
    Task<TeamsSendReceipt> SendFileAsync(long caller, TeamsSendRequest request, CancellationToken ct);

    /// <summary>Claims a staged file as a logical reply to the original conversation.</summary>
    /// <param name="caller">The authenticated original recipient.</param>
    /// <param name="message">The original inbox identifier.</param>
    /// <param name="id">The logical-reply UUID.</param>
    /// <param name="request">The staged descriptor.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The reply receipt.</returns>
    Task<MessageReplyDetails> ReplyFileAsync(long caller, long message, Guid id, MessageReplyBody request, CancellationToken ct);

    /// <summary>Handles the single native consent invoke after the common signed envelope checks.</summary>
    /// <param name="activity">The already authenticated activity.</param>
    /// <param name="raw">The exact validated callback body.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The committed safe protocol status.</returns>
    Task<int> ReceiveFileConsentAsync(TeamsActivity activity, byte[] raw, CancellationToken ct);

    /// <summary>Runs one bounded outbound stage alongside the existing capture loop.</summary>
    /// <param name="ct">Host cancellation.</param>
    /// <returns>Whether one due stage was handled.</returns>
    Task<bool> ProcessFileTransferAsync(CancellationToken ct);
}
