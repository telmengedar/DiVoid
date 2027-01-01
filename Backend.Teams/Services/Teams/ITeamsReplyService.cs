using Backend.Models.Messages;
using Backend.Models.Teams;
using Pooshit.Ocelot.Clients;

namespace Backend.Services.Teams;

/// <summary>Sends the authorized replies to the original Teams conversation and keeps their receipts.</summary>
public interface ITeamsReplyService {
    /// <summary>Returns the recipient-authorized external reply receipt.</summary>
    /// <param name="callerId">The authenticated DiVoid user.</param>
    /// <param name="messageId">The original inbox identifier.</param>
    /// <returns>The public reply receipt.</returns>
    Task<MessageReplyReceipt> GetAsync(long callerId, long messageId);

    /// <summary>Reads the original Connector conversation without changing its reply state.</summary>
    /// <param name="callerId">The authenticated original DiVoid recipient.</param>
    /// <param name="messageId">The original inbox identifier.</param>
    /// <param name="cancellationToken">The requesting caller cancellation.</param>
    /// <returns>The safe native Connector read outcome without member data.</returns>
    Task<MessageReplyDiagnosis> DiagnoseAsync(long callerId, long messageId, CancellationToken cancellationToken);

    /// <summary>Attempts one explicit final response with optional native formatting.</summary>
    /// <param name="callerId">The authenticated original recipient.</param>
    /// <param name="messageId">The retained inbox identifier.</param>
    /// <param name="reply">The immutable requested payload.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>The confirmed or previously accepted receipt.</returns>
    Task<MessageReplyReceipt> ReplyAsync(long callerId, long messageId, MessageReplyBody reply, CancellationToken cancellationToken);

    /// <summary>Reads one existing logical reply without creating or resetting it.</summary>
    /// <param name="callerId">The authenticated original recipient.</param>
    /// <param name="messageId">The retained inbox identifier.</param>
    /// <param name="replyId">The saved logical-message UUID.</param>
    /// <returns>The safe receipt for this UUID.</returns>
    Task<MessageReplyDetails> GetReplyAsync(long callerId, long messageId, Guid replyId);

    /// <summary>Reads the receipt of a reply the caller is already authorized for, without writing.</summary>
    /// <param name="callerId">The authenticated original recipient.</param>
    /// <param name="messageId">The retained inbox identifier.</param>
    /// <param name="replyId">The saved logical-message UUID.</param>
    /// <returns>The safe receipt for this UUID.</returns>
    Task<MessageReplyDetails> ReadReplyAsync(long callerId, long messageId, Guid replyId);

    /// <summary>Claims an independently idempotent reply with optional native formatting.</summary>
    /// <param name="callerId">The authenticated original recipient.</param>
    /// <param name="messageId">The retained inbox identifier.</param>
    /// <param name="replyId">The caller's saved logical-reply UUID.</param>
    /// <param name="reply">The exact requested payload.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>The confirmed or previously accepted receipt.</returns>
    Task<MessageReplyDetails> CreateReplyAsync(long callerId, long messageId, Guid replyId, MessageReplyBody reply, CancellationToken cancellationToken);

    /// <summary>Loads the origin the caller may still answer and read.</summary>
    /// <param name="callerId">The authenticated original recipient.</param>
    /// <param name="messageId">The original inbox identifier.</param>
    /// <param name="transaction">The optional transaction, which skips the retention cleanup.</param>
    /// <returns>The qualified origin.</returns>
    Task<TeamsMessageOrigin> AuthorizedOrigin(long callerId, long messageId, Transaction transaction = null);

    /// <summary>Tells whether the caller may still answer a Teams origin of this message.</summary>
    /// <param name="callerId">The authenticated DiVoid user.</param>
    /// <param name="messageId">The original inbox identifier.</param>
    /// <returns>Whether <see cref="AuthorizedOrigin"/> succeeds.</returns>
    Task<bool> HoldsOriginAsync(long callerId, long messageId);

    /// <summary>Claims a logical reply whose native send is still pending.</summary>
    /// <param name="messageId">The original inbox identifier.</param>
    /// <param name="replyId">The logical-reply key.</param>
    /// <param name="hash">The immutable payload hash.</param>
    /// <param name="transaction">The claim transaction.</param>
    /// <returns>The inserted rows.</returns>
    Task<long> AddPendingReplyAsync(long messageId, string replyId, string hash, Transaction transaction);

    /// <summary>Mirrors a file transfer stage onto its logical reply.</summary>
    /// <param name="file">The transfer row.</param>
    /// <param name="state">The logical state.</param>
    /// <param name="activityId">The confirmed activity.</param>
    /// <param name="errorCode">The stored error category.</param>
    /// <param name="started">The attempt start.</param>
    /// <param name="transaction">The stage transaction.</param>
    /// <returns>The changed rows.</returns>
    Task<long> SetFileOutcomeAsync(TeamsFileTransfer file, DeliveryState state, string activityId, string errorCode, long? started, Transaction transaction);
}
