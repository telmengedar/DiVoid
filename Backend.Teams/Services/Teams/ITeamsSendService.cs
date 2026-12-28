using Backend.Models.Messages;
using Backend.Models.Teams;
using Pooshit.Ocelot.Clients;

namespace Backend.Services.Teams;

/// <summary>Claims and sends caller-owned proactive Teams messages and keeps their receipts.</summary>
public interface ITeamsSendService {
    /// <summary>Whether an enabled user may send freely, by the sender setting or, while it is not set, by the configured senders.</summary>
    /// <param name="callerId">The DiVoid actor.</param>
    /// <param name="transaction">The transaction to read in, if any.</param>
    /// <returns>Whether the user may send.</returns>
    Task<bool> MaySendAsync(long callerId, Transaction transaction = null);

    /// <summary>Requires a user who may send freely and an enabled Teams integration.</summary>
    /// <param name="callerId">The authenticated DiVoid actor.</param>
    /// <param name="transaction">The transaction to read in, if any.</param>
    /// <returns>The authority check.</returns>
    Task AuthorizeSendAsync(long callerId, Transaction transaction = null);

    /// <summary>Inspects one caller-owned receipt without creating or sending anything.</summary>
    /// <param name="callerId">The authenticated DiVoid actor.</param>
    /// <param name="sendId">The saved logical-send UUID.</param>
    /// <returns>The safe durable receipt.</returns>
    Task<TeamsSendReceipt> GetSendAsync(long callerId, Guid sendId);

    /// <summary>Claims one immutable request and attempts its native send at most once per understood retry.</summary>
    /// <param name="callerId">The authenticated DiVoid actor.</param>
    /// <param name="request">The explicit destination and payload.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The confirmed receipt.</returns>
    Task<TeamsSendReceipt> SendAsync(long callerId, TeamsSendRequest request, CancellationToken ct);

    /// <summary>Resolves the requested target into one frozen route.</summary>
    /// <param name="callerId">The sending actor.</param>
    /// <param name="request">The explicit destination.</param>
    /// <returns>The unsaved route.</returns>
    Task<TeamsSend> ResolveSend(long callerId, TeamsSendRequest request);

    /// <summary>Rejects a saved route whose target no longer qualifies.</summary>
    /// <param name="row">The frozen route.</param>
    /// <returns>The validation.</returns>
    Task ValidateFrozenTarget(TeamsSend row);

    /// <summary>Claims one send attempt inside the caller transaction.</summary>
    /// <param name="row">The route, inserted while pending.</param>
    /// <param name="hash">The immutable request hash.</param>
    /// <param name="transaction">The claim transaction.</param>
    /// <returns>True once claimed.</returns>
    Task<bool> ClaimSend(TeamsSend row, string hash, Transaction transaction);

    /// <summary>Claims a file send and leaves it pending for the worker.</summary>
    /// <param name="route">The unsaved route.</param>
    /// <param name="hash">The immutable request hash.</param>
    /// <param name="transaction">The claim transaction.</param>
    /// <returns>The claim.</returns>
    Task ClaimFileSendAsync(TeamsSend route, string hash, Transaction transaction);

    /// <summary>Freezes the personal conversation the Connector created onto a claimed send.</summary>
    /// <param name="row">The claimed route.</param>
    /// <param name="conversationId">The confirmed conversation.</param>
    /// <returns>The route update.</returns>
    Task SavePersonalConversation(TeamsSend row, string conversationId);

    /// <summary>Mirrors a file transfer stage onto its send.</summary>
    /// <param name="file">The transfer row.</param>
    /// <param name="state">The logical state.</param>
    /// <param name="activityId">The confirmed activity.</param>
    /// <param name="started">The attempt start.</param>
    /// <param name="transaction">The stage transaction.</param>
    /// <returns>The changed rows.</returns>
    Task<long> SetFileOutcomeAsync(TeamsFileTransfer file, DeliveryState state, string activityId, long? started, Transaction transaction);

    /// <summary>Writes the outcome of the send an approval claimed.</summary>
    /// <param name="send">The claimed send.</param>
    /// <param name="state">The outcome.</param>
    /// <param name="activityId">The confirmed activity.</param>
    /// <param name="status">The native error status.</param>
    /// <param name="code">The native error code.</param>
    /// <param name="transaction">The outcome transaction.</param>
    /// <returns>The changed rows.</returns>
    Task<long> SetApprovalOutcomeAsync(TeamsSend send, DeliveryState state, string activityId, int? status, string code, Transaction transaction);
}
