using Pooshit.Ocelot.Clients;

namespace Backend.Services.ChannelBindings;

/// <summary>Resolves the protected graph binding which names the recipient of a channel's messages.</summary>
public interface IChannelRecipientBinding {
    /// <summary>Reads one bounded graph snapshot and validates current owner and target eligibility.</summary>
    /// <param name="nodeType">The node type of the channel's binding records.</param>
    /// <param name="identity">The channel identity, which is the binding node's name.</param>
    /// <param name="proofPurpose">The channel's purpose line of the proof.</param>
    /// <param name="secret">The active channel secret which keys the proof.</param>
    /// <param name="transaction">The existing inbox insertion transaction.</param>
    /// <param name="cancellationToken">The incoming request cancellation.</param>
    /// <returns>The recipient and trusted subject tag, or <c>null</c> without one safe, authorized binding.</returns>
    Task<(long RecipientId, string Tag)?> ResolveAsync(string nodeType, string identity, string proofPurpose, string secret,
        Transaction transaction, CancellationToken cancellationToken);
}
