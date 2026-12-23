using Backend.Models.Slack;
using Pooshit.Ocelot.Clients;

namespace Backend.Services.Slack;

/// <summary>Messages to Slack which answer nothing, for allowed senders.</summary>
public interface ISlackSendService {
    /// <summary>Refuses a caller who is not an allowed and enabled sender.</summary>
    /// <param name="callerId">The calling user.</param>
    /// <param name="transaction">The transaction to read in.</param>
    Task AuthorizeAsync(long callerId, Transaction transaction = null);

    /// <summary>Sends one message to a conversation or a person, or returns the receipt of an already confirmed one.</summary>
    /// <param name="callerId">The sending user.</param>
    /// <param name="request">The saved UUID, destination and payload.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>The receipt of the confirmed send.</returns>
    Task<SlackSendReceipt> SendAsync(long callerId, SlackSendRequest request, CancellationToken cancellationToken);

    /// <summary>Reads the receipt of one of the caller's own sends.</summary>
    /// <param name="callerId">The sending user.</param>
    /// <param name="sendId">The UUID of the send.</param>
    /// <returns>The receipt.</returns>
    Task<SlackSendReceipt> GetAsync(long callerId, Guid sendId);
}
