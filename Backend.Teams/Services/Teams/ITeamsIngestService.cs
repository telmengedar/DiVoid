using Microsoft.Teams.Apps.Schema;
using Microsoft.Teams.Apps;

namespace Backend.Services.Teams;

/// <summary>Turns authenticated Teams activities into inbox messages and retained records.</summary>
public interface ITeamsIngestService {
    /// <summary>Queues one authenticated native message using the current protected graph binding.</summary>
    /// <param name="activity">The already validated native Teams message.</param>
    /// <param name="cancellationToken">The request cancellation.</param>
    /// <param name="rawActivity">The exact validated HTTP body, when captured at ingress.</param>
    /// <returns>The committed original inbox identifier, or zero for a bot echo.</returns>
    Task<long> ReceiveAsync(MessageActivity activity, CancellationToken cancellationToken, byte[] rawActivity = null);

    /// <summary>Retains one nonreplyable event without executing supplied commands.</summary>
    /// <param name="activity">The validated native activity.</param>
    /// <param name="raw">The exact validated body.</param>
    /// <param name="status">The protocol response status.</param>
    /// <param name="ct">The request cancellation.</param>
    /// <param name="protocolOutcome">The narrowly dispatched protocol result, when applicable.</param>
    /// <returns>The owning inbox observation identifier.</returns>
    Task<long> ObserveActivityAsync(TeamsActivity activity, byte[] raw, int status, CancellationToken ct, string protocolOutcome = null);

    /// <summary>Observes authenticated bot membership and supplied lifecycle labels without creating inbox messages.</summary>
    /// <param name="activity">The validated native lifecycle activity.</param>
    /// <param name="cancellationToken">The request cancellation.</param>
    /// <param name="rawActivity">The exact validated body for an inbox event observation.</param>
    /// <returns>The atomic observation operation.</returns>
    Task ObserveLifecycleAsync(ConversationUpdateActivity activity, CancellationToken cancellationToken, byte[] rawActivity = null);
}
