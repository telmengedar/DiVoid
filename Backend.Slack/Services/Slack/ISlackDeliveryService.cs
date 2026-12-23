using Backend.Models.Messages;
using Backend.Models.Slack;
using Pooshit.Ocelot.Clients;

namespace Backend.Services.Slack;

/// <summary>Sends to Slack at most once per send UUID and keeps the outcome.</summary>
public interface ISlackDeliveryService {
    /// <summary>Reads the record of one send.</summary>
    /// <param name="callerId">The sending user.</param>
    /// <param name="messageId">The answered inbox message, 0 for a free send.</param>
    /// <param name="sendId">The canonical send UUID.</param>
    /// <returns>The record, or <c>null</c> when the UUID was never claimed.</returns>
    Task<SlackDelivery> FindAsync(long callerId, long messageId, string sendId);

    /// <summary>Tells whether a send was attempted under this UUID, which freezes its destination.</summary>
    /// <param name="callerId">The sending user.</param>
    /// <param name="messageId">The answered inbox message, 0 for a free send.</param>
    /// <param name="sendId">The canonical send UUID.</param>
    /// <returns>Whether a record exists which is more than a staged file.</returns>
    Task<bool> IsClaimedAsync(long callerId, long messageId, string sendId);

    /// <summary>Uploads the bytes of a file to Slack under a send UUID, without making them visible.</summary>
    /// <param name="callerId">The sending user.</param>
    /// <param name="messageId">The answered inbox message, 0 for a free send.</param>
    /// <param name="sendId">The canonical send UUID.</param>
    /// <param name="file">The declared file identity.</param>
    /// <param name="bytes">The unread file bytes.</param>
    /// <param name="authorize">Refuses inside the save transaction when the sender may no longer send.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>The description of the staged file.</returns>
    Task<MessageFileDescriptor> StageAsync(long callerId, long messageId, string sendId, MessageFileDescriptor file, Stream bytes,
        Func<Transaction, Task> authorize, CancellationToken cancellationToken);

    /// <summary>Claims one send and attempts it, or returns the receipt of an already confirmed one.</summary>
    /// <param name="send">The sender, UUID, payload digest and requested destination.</param>
    /// <param name="message">The rendered message.</param>
    /// <param name="authorize">Refuses inside the claim transaction when the sender may no longer send.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>The record of the confirmed send.</returns>
    Task<SlackDelivery> SendAsync(SlackDelivery send, Dictionary<string, object> message, Func<Transaction, Task> authorize, CancellationToken cancellationToken);

    /// <summary>Names the public state of a record; an attempt past its time limit is unknown.</summary>
    /// <param name="delivery">The record.</param>
    /// <returns>The state of a receipt.</returns>
    string StateOf(SlackDelivery delivery);
}
