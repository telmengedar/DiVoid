using Pooshit.Ocelot.Clients;

namespace Backend.Services.Slack;

/// <summary>The list of channels which are open for partners.</summary>
public interface ISlackPartnerChannels {
    /// <summary>Reads whether the trusted list node has a line which is exactly this channel.</summary>
    /// <param name="channel">The channel identifier.</param>
    /// <returns>Whether the channel is listed.</returns>
    Task<bool> IsListedAsync(string channel);

    /// <summary>Determines whether a recipient may change the list, which empties it for them.</summary>
    /// <param name="recipientId">The receiving user.</param>
    /// <param name="transaction">The inbox insertion transaction.</param>
    /// <returns>Whether the recipient owns the list or holds administrator permission.</returns>
    Task<bool> MayBeChangedByAsync(long recipientId, Transaction transaction);
}
