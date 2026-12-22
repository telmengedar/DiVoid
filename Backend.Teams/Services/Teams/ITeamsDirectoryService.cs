using Backend.Models.Messages;
using Backend.Models.Teams;
using Microsoft.Teams.Apps.Schema;
using Microsoft.Teams.Apps;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.AspNetCore.Services.Formatters.DataStream;
using Pooshit.Ocelot.Clients;

namespace Backend.Services.Teams;

/// <summary>Keeps the observed Teams targets and people and serves the recipient-scoped listings.</summary>
public interface ITeamsDirectoryService {
    /// <summary>Lists only the caller's known targets for the current bot and allowed activity tenants.</summary>
    /// <param name="callerId">The enabled authenticated observation owner.</param>
    /// <param name="filter">Public projection and paging controls.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The scoped standard page.</returns>
    Task<AsyncPageResponseWriter<TeamsTargetDetails>> ListTargets(long callerId, ListFilter filter, CancellationToken ct);

    /// <summary>Lists only the caller's supplied people observations for the current bot and allowed tenants.</summary>
    /// <param name="callerId">The enabled authenticated observation owner.</param>
    /// <param name="filter">Public projection and paging controls.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The scoped standard page.</returns>
    Task<AsyncPageResponseWriter<TeamsPersonDetails>> ListPeople(long callerId, ListFilter filter, CancellationToken ct);

    /// <summary>Lists the Teams channel metadata of the caller's own inbox messages among the requested ids.</summary>
    /// <param name="callerId">The authenticated inbox recipient.</param>
    /// <param name="messageIds">The requested inbox message identifiers, at most one inbox page.</param>
    /// <param name="filter">Public fields, sort and paging controls.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The recipient-scoped standard page.</returns>
    Task<AsyncPageResponseWriter<TeamsInboxMessageDetails>> ListInboxMessages(long callerId, long[] messageIds, ListFilter filter, CancellationToken ct);

    /// <summary>Applies supplied lifecycle labels and membership to the known targets.</summary>
    /// <param name="activity">The validated lifecycle activity.</param>
    /// <param name="metadata">Its public metadata.</param>
    /// <param name="recipientId">The observing recipient.</param>
    /// <param name="tenantId">The activity tenant.</param>
    /// <param name="transaction">The observation transaction.</param>
    /// <returns>The observation operation.</returns>
    Task ObserveMembershipAsync(ConversationUpdateActivity activity, TeamsMessageMetadata metadata, long recipientId, string tenantId, Transaction transaction);

    /// <summary>Records the conversation and the people one activity names.</summary>
    /// <param name="activity">The validated activity.</param>
    /// <param name="metadata">Its public metadata.</param>
    /// <param name="recipientId">The observing recipient.</param>
    /// <param name="tenantId">The activity tenant.</param>
    /// <param name="installed">The observed membership, or null.</param>
    /// <param name="transaction">The observation transaction.</param>
    /// <returns>The observation operation.</returns>
    Task ObserveTarget(TeamsActivity activity, TeamsMessageMetadata metadata, long recipientId, string tenantId, bool? installed, Transaction transaction);

    /// <summary>Saves the personal conversation the Connector created for a claimed send.</summary>
    /// <param name="route">The claimed route.</param>
    /// <param name="conversationId">The confirmed conversation.</param>
    /// <param name="transaction">The route transaction.</param>
    /// <returns>The target key.</returns>
    Task<string> SavePersonalTargetAsync(TeamsSend route, string conversationId, Transaction transaction);

    /// <summary>Determines whether a target belongs to the caller, the current bot and an allowed tenant.</summary>
    /// <param name="target">The observed target.</param>
    /// <param name="callerId">The sending actor.</param>
    /// <returns>Whether the target qualifies.</returns>
    bool Qualified(TeamsTarget target, long callerId);
}
