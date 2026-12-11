using System.Net;
using Backend.Errors.Exceptions;
using Backend.Models.Messages;
using Backend.Models.Teams;
using Backend.Models.Users;
using Backend.Services.Messages;
using Microsoft.Teams.Apps;
using Microsoft.Teams.Core;
using Microsoft.Teams.Core.Http;
using Microsoft.Teams.Core.Schema;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Tokens;

namespace Backend.Services.Teams;

/// <summary>Claims and sends caller-owned proactive Teams messages.</summary>
public sealed partial class TeamsMessageService {
    /// <summary>Requires an enabled explicitly allowed sender and an enabled Teams integration.</summary>
    /// <param name="callerId">The authenticated DiVoid actor.</param>
    /// <returns>The authority check.</returns>
    public async Task AuthorizeSendAsync(long callerId) {
        if (callerId <= 0 || !options.AllowedSenderIds.Contains(callerId) ||
            await database.Load<User>(DB.Count()).Where(user => user.Id == callerId && user.Enabled).ExecuteScalarAsync<long>() != 1)
            throw SendError(HttpStatusCode.Forbidden, "send-forbidden", "This caller is not allowed to use Teams free sends.");
        if (!options.Enabled)
            throw SendError(HttpStatusCode.ServiceUnavailable, "teams-unavailable", "Teams is disabled.");
    }

    static string SendKey(long callerId, string sendId) => Digest(callerId.ToString(System.Globalization.CultureInfo.InvariantCulture), sendId);

    /// <summary>Inspects one caller-owned receipt without creating or sending anything.</summary>
    /// <param name="callerId">The authenticated DiVoid actor.</param>
    /// <param name="sendId">The saved logical-send UUID.</param>
    /// <returns>The safe durable receipt.</returns>
    public async Task<TeamsSendReceipt> GetSendAsync(long callerId, Guid sendId) {
        await AuthorizeSendAsync(callerId);
        string key = SendKey(callerId, sendId.ToString("D"));
        TeamsSend row = await database.Load<TeamsSend>().Where(row => row.Key == key && row.CallerId == callerId).ExecuteEntityAsync();
        if (row == null)
            throw SendError(HttpStatusCode.NotFound, "send-not-found", "No receipt exists for this caller and send ID.");
        TeamsSendReceipt receipt = SendReceipt(row);
        receipt.File = await FileReceiptAsync(callerId, 0, sendId);
        return receipt;
    }

    /// <summary>Claims one immutable request and attempts its native send at most once per understood retry.</summary>
    /// <param name="callerId">The authenticated DiVoid actor.</param>
    /// <param name="request">The explicit destination and payload.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The confirmed receipt.</returns>
    public async Task<TeamsSendReceipt> SendAsync(long callerId, TeamsSendRequest request, CancellationToken ct) {
        await AuthorizeSendAsync(callerId);
        if (request?.Format == "file") return await SendFileAsync(callerId, request, ct);
        string hash = ValidateSend(request);
        if (await LoadFile(callerId, 0, Guid.Parse(request.SendId)) != null)
            throw SendError(HttpStatusCode.Conflict, "file-conflict", "The UUID identifies a staged file operation.");
        string id = Guid.Parse(request.SendId).ToString("D");
        string key = SendKey(callerId, id);
        ct.ThrowIfCancellationRequested();
        TeamsSend row = await database.Load<TeamsSend>().Where(row => row.Key == key && row.CallerId == callerId).ExecuteEntityAsync();
        if (row != null) {
            CheckSend(row, hash);
            if (row.State == TeamsReplyState.Sent)
                return SendReceipt(row);
            await ValidateFrozenTarget(row);
        } else {
            row = await ResolveSend(callerId, request);
            row.Key = key;
            row.SendId = id;
            row.BodyHash = hash;
            row.Format = request.Format;
            row.CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }
        MessageActivityInput payload = SendPayload(request, row);
        ct.ThrowIfCancellationRequested();
        try {
            await ClaimSend(row, hash);
        } catch (Exception exception) when (IsUniqueViolation(exception)) {
            TeamsSend original = await database.Load<TeamsSend>().Where(saved => saved.Key == key && saved.CallerId == callerId).ExecuteEntityAsync();
            if (original == null)
                throw;
            CheckSend(original, hash);
            if (original.State == TeamsReplyState.Sent)
                return SendReceipt(original);
            throw SendError(HttpStatusCode.Conflict, "send-outcome-unknown", "Another attempt owns this send. Inspect its receipt.");
        }
        TeamsSendObservation observation = new();
        TeamsSendObservation.Current.Value = observation;
        try {
            string outbound = await SendNativeAsync(async token => {
                if (row.NativeConversationId == null) {
                    CreateConversationResponse created = await connector.CreateConversationAsync(new ConversationParameters {
                        IsGroup = false, Bot = new ChannelAccount { Id = row.BotId },
                        Members = [new ChannelAccount { Id = row.UserId }], TenantId = row.TenantId
                    }, new Uri(row.ServiceUrl), requestContext: new BotRequestContext { BotAppId = options.BotAppId }, cancellationToken: token);
                    if (string.IsNullOrWhiteSpace(created?.Id))
                        throw new InvalidOperationException("Native personal conversation confirmation is incomplete.");
                    await SavePersonalConversation(row, created.Id);
                }
#pragma warning disable ExperimentalTeamsThreading
                return row.ThreadRootActivityId == null
                    ? await connector.SendActivityAsync(row.NativeConversationId, payload, new Uri(row.ServiceUrl),
                        requestContext: new BotRequestContext { BotAppId = options.BotAppId }, cancellationToken: token)
                    : await connector.SendReplyChainActivityAsync(row.NativeConversationId, row.ThreadRootActivityId, payload, new Uri(row.ServiceUrl),
                        requestContext: new BotRequestContext { BotAppId = options.BotAppId }, cancellationToken: token);
#pragma warning restore ExperimentalTeamsThreading
            }, (state, category, activityId) => PersistSend(row, state, activityId, observation), ct, 0, row.SendId, observation);
            row.State = TeamsReplyState.Sent;
            row.OutboundActivityId = outbound;
            return SendReceipt(row);
        } finally {
            TeamsSendObservation.Current.Value = null;
        }
    }

    static void CheckSend(TeamsSend row, string hash) {
        if (row.BodyHash != hash)
            throw SendError(HttpStatusCode.Conflict, "send-conflict", "This send UUID identifies a different request.");
        if (row.State is TeamsReplyState.Sending or TeamsReplyState.Unknown)
            throw SendError(HttpStatusCode.Conflict, "send-outcome-unknown", "This send is in progress or uncertain. Inspect its receipt; do not resend.");
    }

    bool Qualified(TeamsTarget target, long callerId) => target != null && target.RecipientId == callerId && target.BotAppId == options.BotAppId &&
        Guid.TryParse(target.TenantId, out Guid tenant) && (options.AllowedTenantIds.Count == 0 || options.AllowedTenantIds.Contains(tenant));

    static void Available(TeamsTarget target) {
        if (target.Installed == false)
            throw SendError(HttpStatusCode.Conflict, "bot-not-installed", "The bot was observed removed from this target.");
        if (target.Installed != true || string.IsNullOrWhiteSpace(target.BotId) ||
            !Uri.TryCreate(target.ServiceUrl, UriKind.Absolute, out Uri url) || url.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(url.UserInfo) || !string.IsNullOrEmpty(url.Query) || !string.IsNullOrEmpty(url.Fragment))
            throw SendError(HttpStatusCode.Conflict, "target-unavailable", "This target has no qualified installed native route.");
    }

    async Task<TeamsSend> ResolveSend(long callerId, TeamsSendRequest request) {
        List<TeamsTarget> targets = new();
        await foreach (TeamsTarget target in database.Load<TeamsTarget>().Where(target => target.RecipientId == callerId && target.BotAppId == options.BotAppId).ExecuteEntitiesAsync())
            if (Qualified(target, callerId))
                targets.Add(target);
        TeamsTarget selected;
        bool create = false;
        if (request.Target.ConversationId != null) {
            TeamsTarget[] matching = targets.Where(target => target.ConversationId == request.Target.ConversationId).ToArray();
            selected = OneTarget(matching);
        } else {
            List<TeamsPerson> people = new();
            await foreach (TeamsPerson person in database.Load<TeamsPerson>().Where(person => person.RecipientId == callerId && person.BotAppId == options.BotAppId && person.UserId == request.Target.UserId).ExecuteEntitiesAsync())
                if (Guid.TryParse(person.TenantId, out Guid tenant) && (options.AllowedTenantIds.Count == 0 || options.AllowedTenantIds.Contains(tenant)))
                    people.Add(person);
            if (people.Count == 0)
                throw SendError(HttpStatusCode.NotFound, "target-unknown", "No such target is known to this caller.");
            if (people.Count != 1)
                throw SendError(HttpStatusCode.Conflict, "target-ambiguous", "The account has multiple qualified identities.");
            TeamsTarget[] personal = targets.Where(target => target.Type == "personal" && target.PersonalUserId == request.Target.UserId && target.TenantId == people[0].TenantId).ToArray();
            create = personal.Length == 0;
            selected = create ? targets.SingleOrDefault(target => target.Key == people[0].SourceTargetKey) : OneTarget(personal);
            if (selected == null)
                throw SendError(HttpStatusCode.Conflict, "target-unavailable", "The account has no qualified native route.");
        }
        Available(selected);
        if (request.ThreadRootActivityId != null && (selected.Type != "channel" || request.Target.UserId != null))
            throw SendError(HttpStatusCode.BadRequest, "invalid-body", "Explicit thread roots are supported only for channel targets.");
        string native = create ? null : selected.Type == "channel" ? selected.ChannelId : selected.ConversationId;
        if (!create && (selected.Type is not ("channel" or "personal" or "groupChat") || string.IsNullOrWhiteSpace(native)))
            throw SendError(HttpStatusCode.Conflict, "target-unavailable", "The target has no supplied native containing address.");
        return new TeamsSend { CallerId = callerId, ConversationId = request.Target.ConversationId, UserId = request.Target.UserId,
            TargetKey = selected.Key, BotAppId = selected.BotAppId, TenantId = selected.TenantId, ServiceUrl = selected.ServiceUrl,
            BotId = selected.BotId, NativeConversationId = native, ResolvedConversationId = native,
            ThreadRootActivityId = request.ThreadRootActivityId, State = TeamsReplyState.Pending };
    }

    static TeamsTarget OneTarget(TeamsTarget[] matching) => matching.Length switch {
        0 => throw SendError(HttpStatusCode.NotFound, "target-unknown", "No such target is known to this caller."),
        1 => matching[0],
        _ => throw SendError(HttpStatusCode.Conflict, "target-ambiguous", "Multiple qualified routes identify this target.")
    };

    async Task ValidateFrozenTarget(TeamsSend row) {
        TeamsTarget target = await database.Load<TeamsTarget>().Where(target => target.Key == row.TargetKey).ExecuteEntityAsync();
        if (!Qualified(target, row.CallerId) || row.BotAppId != options.BotAppId || row.TenantId != target.TenantId)
            throw SendError(HttpStatusCode.Conflict, "target-unavailable", "The saved target is no longer qualified.");
        Available(target);
    }

    Task ClaimSend(TeamsSend row, string hash) => MessageService.Transact(database,
        transaction => ClaimSend(row, hash, transaction));

    async Task<bool> ClaimSend(TeamsSend row, string hash, Transaction transaction) {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (row.State == TeamsReplyState.Pending) {
            await database.Insert<TeamsSend>().Columns(saved => saved.Key, saved => saved.CallerId, saved => saved.SendId,
                saved => saved.ConversationId, saved => saved.UserId, saved => saved.Format, saved => saved.BodyHash, saved => saved.State,
                saved => saved.CreatedAt, saved => saved.TargetKey, saved => saved.BotAppId, saved => saved.TenantId, saved => saved.ServiceUrl,
                saved => saved.BotId, saved => saved.NativeConversationId, saved => saved.ResolvedConversationId, saved => saved.ThreadRootActivityId)
                .Values(row.Key, row.CallerId, row.SendId, row.ConversationId, row.UserId, row.Format, hash, TeamsReplyState.Pending,
                    row.CreatedAt, row.TargetKey, row.BotAppId, row.TenantId, row.ServiceUrl, row.BotId, row.NativeConversationId,
                    row.ResolvedConversationId, row.ThreadRootActivityId).ExecuteAsync(transaction);
        }
        TeamsReplyState previous = row.State;
        long? started = now;
        long changed = await database.Update<TeamsSend>().Set(saved => saved.State == TeamsReplyState.Sending,
            saved => saved.AttemptStartedAt == started, saved => saved.TeamsStatus == null, saved => saved.TeamsCode == null)
            .Where(saved => saved.Key == row.Key && saved.CallerId == row.CallerId && saved.BodyHash == hash && saved.State == previous).ExecuteAsync(transaction);
        if (changed != 1)
            throw SendError(HttpStatusCode.Conflict, "send-outcome-unknown", "Another attempt owns this send. Inspect its receipt.");
        row.State = TeamsReplyState.Sending;
        row.AttemptStartedAt = started;
        row.TeamsStatus = null;
        row.TeamsCode = null;
        return true;
    }

    Task<long> PersistSend(TeamsSend row, TeamsReplyState state, string activityId, TeamsSendObservation observation) {
        row.TeamsStatus = state == TeamsReplyState.Sent ? null : observation.Status;
        row.TeamsCode = state == TeamsReplyState.Sent ? null : observation.Code;
        return database.Update<TeamsSend>().Set(saved => saved.State == state, saved => saved.OutboundActivityId == activityId,
            saved => saved.TeamsStatus == row.TeamsStatus, saved => saved.TeamsCode == row.TeamsCode)
            .Where(saved => saved.Key == row.Key && saved.CallerId == row.CallerId && saved.State == TeamsReplyState.Sending && saved.AttemptStartedAt == row.AttemptStartedAt).ExecuteAsync();
    }

    Task SavePersonalConversation(TeamsSend row, string conversationId) => MessageService.Transact(database, async transaction => {
        string key = Digest(row.BotAppId, row.TenantId, row.CallerId.ToString(System.Globalization.CultureInfo.InvariantCulture), conversationId);
        TeamsTarget target = await database.Load<TeamsTarget>().Where(target => target.Key == key).ExecuteEntityAsync(transaction);
        bool insert = target == null;
        target ??= new TeamsTarget { Key = key, BotAppId = row.BotAppId, TenantId = row.TenantId, RecipientId = row.CallerId,
            ConversationId = conversationId, Type = "personal", PersonalUserId = row.UserId, ServiceUrl = row.ServiceUrl, BotId = row.BotId, Installed = true };
        if (!Qualified(target, row.CallerId) || target.ConversationId != conversationId || target.PersonalUserId != row.UserId)
            throw new InvalidOperationException("The confirmed personal target identity does not match the saved claim.");
        await SaveTarget(target, insert, transaction);
        long changed = await database.Update<TeamsSend>().Set(saved => saved.NativeConversationId == conversationId,
            saved => saved.ResolvedConversationId == conversationId, saved => saved.TargetKey == key)
            .Where(saved => saved.Key == row.Key && saved.State == TeamsReplyState.Sending && saved.AttemptStartedAt == row.AttemptStartedAt).ExecuteAsync(transaction);
        if (changed != 1)
            throw new InvalidOperationException("The confirmed personal route could not be saved.");
        row.NativeConversationId = conversationId;
        row.ResolvedConversationId = conversationId;
        row.TargetKey = key;
        return true;
    });

    static TeamsSendReceipt SendReceipt(TeamsSend row) => new() {
        SendId = Guid.Parse(row.SendId), Transport = "teams", Target = new() { ConversationId = row.ConversationId, UserId = row.UserId },
        Format = row.Format, State = row.State == TeamsReplyState.Sending && row.AttemptStartedAt <= DateTimeOffset.UtcNow.AddSeconds(-15).ToUnixTimeSeconds()
            ? "unknown" : row.State.ToString().ToLowerInvariant(), OutboundActivityId = row.OutboundActivityId,
        ResolvedConversationId = row.ResolvedConversationId, TeamsStatus = row.TeamsStatus, TeamsCode = row.TeamsCode
    };
}
