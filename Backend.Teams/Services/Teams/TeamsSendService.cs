using System.Globalization;
using System.Net;
using Backend.Models.Messages;
using Backend.Models.Teams;
using Backend.Services.OperatorLists;
using Backend.Services.Transactions;
using Backend.Services.Users;
using Microsoft.Teams.Apps;
using Microsoft.Teams.Core;
using Microsoft.Teams.Core.Http;
using Microsoft.Teams.Core.Schema;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;

namespace Backend.Services.Teams;

/// <inheritdoc />
public sealed class TeamsSendService : ITeamsSendService {
    readonly IEntityManager database;
    readonly UnitOfWorkRunner units;
    readonly TeamsRoutingOptions options;
    readonly ConversationClient connector;
    readonly IUserService users;
    readonly ITeamsDirectoryService directory;
    readonly IOperatorListReader lists;
    readonly ILogger<TeamsSendService> logger;

    /// <summary>Creates the proactive sends.</summary>
    /// <param name="database">The application database.</param>
    /// <param name="units">The unit-of-work runner.</param>
    /// <param name="options">The trusted bot configuration.</param>
    /// <param name="connector">The authenticated native Connector client.</param>
    /// <param name="users">The core user checks.</param>
    /// <param name="directory">The observed targets.</param>
    /// <param name="lists">The operator lists.</param>
    /// <param name="logger">The application failure logger.</param>
    public TeamsSendService(IEntityManager database, UnitOfWorkRunner units, TeamsRoutingOptions options, ConversationClient connector, IUserService users,
        ITeamsDirectoryService directory, IOperatorListReader lists, ILogger<TeamsSendService> logger) {
        this.database = database;
        this.units = units;
        this.options = options;
        this.connector = connector;
        this.users = users;
        this.directory = directory;
        this.lists = lists;
        this.logger = logger;
    }

    /// <inheritdoc />
    public async Task<bool> MaySendAsync(long callerId, Transaction transaction = null) {
        (OperatorListState state, string[] lines) = await lists.ReadAsync("teams-allowed-senders", transaction);
        bool listed = state switch {
            OperatorListState.Present => lines.Contains(callerId.ToString(CultureInfo.InvariantCulture)),
            OperatorListState.Absent => options.AllowedSenderIds.Contains(callerId),
            _ => false
        };
        if (!listed || !await users.IsEnabled(callerId, transaction))
            return false;
        if (state == OperatorListState.Absent)
            logger.LogWarning("event=teams.senders.fallback userId={UserId}", callerId);
        return true;
    }

    /// <inheritdoc />
    public async Task AuthorizeSendAsync(long callerId, Transaction transaction = null) {
        if (callerId <= 0 || !await MaySendAsync(callerId, transaction))
            throw TeamsOutbound.SendError(HttpStatusCode.Forbidden, "send-forbidden", "This caller is not allowed to use Teams free sends.");
        if (!options.Enabled)
            throw TeamsOutbound.SendError(HttpStatusCode.ServiceUnavailable, "teams-unavailable", "Teams is disabled.");
    }

    /// <inheritdoc />
    public async Task<TeamsSendReceipt> GetSendAsync(long callerId, Guid sendId) {
        await AuthorizeSendAsync(callerId);
        string key = TeamsPersistence.SendKey(callerId, sendId.ToString("D"));
        TeamsSend row = await database.Load<TeamsSend>().Where(row => row.Key == key && row.CallerId == callerId).ExecuteEntityAsync();
        if (row == null)
            throw TeamsOutbound.SendError(HttpStatusCode.NotFound, "send-not-found", "No receipt exists for this caller and send ID.");
        TeamsSendReceipt receipt = SendReceipt(row);
        receipt.File = await TeamsFileRows.FileReceiptAsync(database, callerId, 0, sendId);
        return receipt;
    }

    /// <inheritdoc />
    public async Task<TeamsSendReceipt> SendAsync(long callerId, TeamsSendRequest request, CancellationToken ct) {
        await AuthorizeSendAsync(callerId);
        string hash = ValidateSend(request);
        if (await TeamsFileRows.LoadFile(database, callerId, 0, Guid.Parse(request.SendId)) != null)
            throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "file-conflict", "The UUID identifies a staged file operation.");
        string id = Guid.Parse(request.SendId).ToString("D");
        string key = TeamsPersistence.SendKey(callerId, id);
        ct.ThrowIfCancellationRequested();
        TeamsSend row = await database.Load<TeamsSend>().Where(row => row.Key == key && row.CallerId == callerId).ExecuteEntityAsync();
        if (row != null) {
            CheckSend(row, hash);
            if (row.State == DeliveryState.Sent)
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
        } catch (Exception exception) when (UnitOfWorkRunner.IsUniqueViolation(exception)) {
            TeamsSend original = await database.Load<TeamsSend>().Where(saved => saved.Key == key && saved.CallerId == callerId).ExecuteEntityAsync();
            if (original == null)
                throw;
            CheckSend(original, hash);
            if (original.State == DeliveryState.Sent)
                return SendReceipt(original);
            throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "send-outcome-unknown", "Another attempt owns this send. Inspect its receipt.");
        }
        TeamsSendObservation observation = new();
        TeamsSendObservation.Current.Value = observation;
        try {
            string outbound = await TeamsOutbound.SendNativeAsync(logger, async token => {
                if (row.NativeConversationId == null) {
                    CreateConversationResponse created = await connector.CreateConversationAsync(new ConversationParameters {
                        IsGroup = false,
                        Bot = new ChannelAccount { Id = row.BotId },
                        Members = [new ChannelAccount { Id = row.UserId }],
                        TenantId = row.TenantId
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
            row.State = DeliveryState.Sent;
            row.OutboundActivityId = outbound;
            return SendReceipt(row);
        } finally {
            TeamsSendObservation.Current.Value = null;
        }
    }

    /// <inheritdoc />
    public async Task<TeamsSend> ResolveSend(long callerId, TeamsSendRequest request) {
        List<TeamsTarget> targets = new();
        await foreach (TeamsTarget target in database.Load<TeamsTarget>().Where(target => target.RecipientId == callerId && target.BotAppId == options.BotAppId).ExecuteEntitiesAsync())
            if (directory.Qualified(target, callerId))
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
                throw TeamsOutbound.SendError(HttpStatusCode.NotFound, "target-unknown", "No such target is known to this caller.");
            if (people.Count != 1)
                throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "target-ambiguous", "The account has multiple qualified identities.");
            TeamsTarget[] personal = targets.Where(target => target.Type == "personal" && target.PersonalUserId == request.Target.UserId && target.TenantId == people[0].TenantId).ToArray();
            create = personal.Length == 0;
            selected = create ? targets.SingleOrDefault(target => target.Key == people[0].SourceTargetKey) : OneTarget(personal);
            if (selected == null)
                throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "target-unavailable", "The account has no qualified native route.");
        }
        Available(selected);
        if (request.ThreadRootActivityId != null && (selected.Type != "channel" || request.Target.UserId != null))
            throw TeamsOutbound.SendError(HttpStatusCode.BadRequest, "invalid-body", "Explicit thread roots are supported only for channel targets.");
        string native = create ? null : selected.Type == "channel" ? selected.ChannelId : selected.ConversationId;
        if (!create && (selected.Type is not ("channel" or "personal" or "groupChat") || string.IsNullOrWhiteSpace(native)))
            throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "target-unavailable", "The target has no supplied native containing address.");
        return new TeamsSend {
            CallerId = callerId,
            ConversationId = request.Target.ConversationId,
            UserId = request.Target.UserId,
            TargetKey = selected.Key,
            BotAppId = selected.BotAppId,
            TenantId = selected.TenantId,
            ServiceUrl = selected.ServiceUrl,
            BotId = selected.BotId,
            NativeConversationId = native,
            ResolvedConversationId = native,
            ThreadRootActivityId = request.ThreadRootActivityId,
            State = DeliveryState.Pending
        };
    }

    /// <inheritdoc />
    public async Task ValidateFrozenTarget(TeamsSend row) {
        TeamsTarget target = await database.Load<TeamsTarget>().Where(target => target.Key == row.TargetKey).ExecuteEntityAsync();
        if (!directory.Qualified(target, row.CallerId) || row.BotAppId != options.BotAppId || row.TenantId != target.TenantId)
            throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "target-unavailable", "The saved target is no longer qualified.");
        Available(target);
    }

    Task ClaimSend(TeamsSend row, string hash) => units.RunAsync(
        transaction => ClaimSend(row, hash, transaction));

    /// <inheritdoc />
    public async Task<bool> ClaimSend(TeamsSend row, string hash, Transaction transaction) {
        await AuthorizeSendAsync(row.CallerId, transaction);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (row.State == DeliveryState.Pending) {
            await database.Insert<TeamsSend>().Columns(saved => saved.Key, saved => saved.CallerId, saved => saved.SendId,
                saved => saved.ConversationId, saved => saved.UserId, saved => saved.Format, saved => saved.BodyHash, saved => saved.State,
                saved => saved.CreatedAt, saved => saved.TargetKey, saved => saved.BotAppId, saved => saved.TenantId, saved => saved.ServiceUrl,
                saved => saved.BotId, saved => saved.NativeConversationId, saved => saved.ResolvedConversationId, saved => saved.ThreadRootActivityId)
                .Values(row.Key, row.CallerId, row.SendId, row.ConversationId, row.UserId, row.Format, hash, DeliveryState.Pending,
                    row.CreatedAt, row.TargetKey, row.BotAppId, row.TenantId, row.ServiceUrl, row.BotId, row.NativeConversationId,
                    row.ResolvedConversationId, row.ThreadRootActivityId).ExecuteAsync(transaction);
        }
        DeliveryState previous = row.State;
        long? started = now;
        long changed = await database.Update<TeamsSend>().Set(saved => saved.State == DeliveryState.Sending,
            saved => saved.AttemptStartedAt == started, saved => saved.TeamsStatus == null, saved => saved.TeamsCode == null)
            .Where(saved => saved.Key == row.Key && saved.CallerId == row.CallerId && saved.BodyHash == hash && saved.State == previous).ExecuteAsync(transaction);
        if (changed != 1)
            throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "send-outcome-unknown", "Another attempt owns this send. Inspect its receipt.");
        row.State = DeliveryState.Sending;
        row.AttemptStartedAt = started;
        row.TeamsStatus = null;
        row.TeamsCode = null;
        return true;
    }

    /// <inheritdoc />
    public async Task ClaimFileSendAsync(TeamsSend route, string hash, Transaction transaction) {
        await ClaimSend(route, hash, transaction);
        await database.Update<TeamsSend>().Set(x => x.State == DeliveryState.Pending).Where(x => x.Key == route.Key && x.BodyHash == hash).ExecuteAsync(transaction);
    }

    /// <inheritdoc />
    public Task SavePersonalConversation(TeamsSend row, string conversationId) => units.RunAsync(async transaction => {
        string key = await directory.SavePersonalTargetAsync(row, conversationId, transaction);
        long changed = await database.Update<TeamsSend>().Set(saved => saved.NativeConversationId == conversationId,
            saved => saved.ResolvedConversationId == conversationId, saved => saved.TargetKey == key)
            .Where(saved => saved.Key == row.Key && saved.State == DeliveryState.Sending && saved.AttemptStartedAt == row.AttemptStartedAt).ExecuteAsync(transaction);
        if (changed != 1)
            throw new InvalidOperationException("The confirmed personal route could not be saved.");
        row.NativeConversationId = conversationId;
        row.ResolvedConversationId = conversationId;
        row.TargetKey = key;
        return true;
    });

    /// <inheritdoc />
    public Task<long> SetFileOutcomeAsync(TeamsFileTransfer file, DeliveryState state, string activityId, long? started, Transaction transaction) {
        string key = TeamsPersistence.SendKey(file.CallerId, file.OperationId);
        return database.Update<TeamsSend>().Set(x => x.State == state, x => x.OutboundActivityId == activityId, x => x.AttemptStartedAt == started)
            .Where(x => x.Key == key && x.BodyHash == file.BodyHash).ExecuteAsync(transaction);
    }

    /// <inheritdoc />
    public Task<long> SetApprovalOutcomeAsync(TeamsSend send, DeliveryState state, string activityId, int? status, string code, Transaction transaction) =>
        database.Update<TeamsSend>().Set(value => value.State == state, value => value.OutboundActivityId == activityId,
                value => value.TeamsStatus == status, value => value.TeamsCode == code)
            .Where(value => value.Key == send.Key && value.State == DeliveryState.Sending && value.AttemptStartedAt == send.AttemptStartedAt).ExecuteAsync(transaction);

    static void CheckSend(TeamsSend row, string hash) {
        if (row.BodyHash != hash)
            throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "send-conflict", "This send UUID identifies a different request.");
        if (row.State is DeliveryState.Sending or DeliveryState.Unknown)
            throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "send-outcome-unknown", "This send is in progress or uncertain. Inspect its receipt; do not resend.");
    }

    static void Available(TeamsTarget target) {
        if (target.Installed == false)
            throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "bot-not-installed", "The bot was observed removed from this target.");
        if (target.Installed != true || string.IsNullOrWhiteSpace(target.BotId) ||
            !Uri.TryCreate(target.ServiceUrl, UriKind.Absolute, out Uri url) || url.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(url.UserInfo) || !string.IsNullOrEmpty(url.Query) || !string.IsNullOrEmpty(url.Fragment))
            throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "target-unavailable", "This target has no qualified installed native route.");
    }

    static TeamsTarget OneTarget(TeamsTarget[] matching) => matching.Length switch {
        0 => throw TeamsOutbound.SendError(HttpStatusCode.NotFound, "target-unknown", "No such target is known to this caller."),
        1 => matching[0],
        _ => throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "target-ambiguous", "Multiple qualified routes identify this target.")
    };

    static string ValidateSend(TeamsSendRequest request) {
        if (request == null || !Guid.TryParse(request.SendId, out Guid sendId) || sendId.ToString("D")[14] != '4' || "89ab".IndexOf(sendId.ToString("D")[19]) < 0 || sendId == Guid.Empty ||
            request.Target == null || string.IsNullOrWhiteSpace(request.Target.ConversationId) == string.IsNullOrWhiteSpace(request.Target.UserId) ||
            (request.Target.ConversationId != null && string.IsNullOrWhiteSpace(request.Target.ConversationId)) ||
            (request.Target.UserId != null && string.IsNullOrWhiteSpace(request.Target.UserId)) ||
            (request.ThreadRootActivityId != null && string.IsNullOrWhiteSpace(request.ThreadRootActivityId)))
            throw TeamsOutbound.SendError(HttpStatusCode.BadRequest, "invalid-body", "Supply a UUIDv4, one known target and one supported payload.");
        if (request.File != null) throw TeamsOutbound.SendError(HttpStatusCode.BadRequest, "invalid-body", "A staged file requires format=file.");
        TeamsOutbound.ValidateContent(request.Format, request.Text, request.Card);
        Dictionary<string, object> fields = Json.Read<Dictionary<string, object>>(Json.WriteString(request));
        fields.Remove(nameof(TeamsSendRequest.SendId));
        return TeamsPersistence.Digest(Json.WriteString(TeamsOutbound.Canonical(fields)));
    }

    static MessageActivityInput SendPayload(TeamsSendRequest request, TeamsSend route) {
        MessageActivityInput activity = TeamsOutbound.ContentPayload(request.Format, request.Text, request.Card, request.Mentions, route.BotId);
        TeamsOutbound.ValidateFinalPayload(activity);
        return activity;
    }

    Task<long> PersistSend(TeamsSend row, DeliveryState state, string activityId, TeamsSendObservation observation) {
        row.TeamsStatus = state == DeliveryState.Sent ? null : observation.Status;
        row.TeamsCode = state == DeliveryState.Sent ? null : observation.Code;
        return database.Update<TeamsSend>().Set(saved => saved.State == state, saved => saved.OutboundActivityId == activityId,
            saved => saved.TeamsStatus == row.TeamsStatus, saved => saved.TeamsCode == row.TeamsCode)
            .Where(saved => saved.Key == row.Key && saved.CallerId == row.CallerId && saved.State == DeliveryState.Sending && saved.AttemptStartedAt == row.AttemptStartedAt).ExecuteAsync();
    }

    static TeamsSendReceipt SendReceipt(TeamsSend row) => new() {
        SendId = Guid.Parse(row.SendId),
        Transport = "teams",
        Target = new() { ConversationId = row.ConversationId, UserId = row.UserId },
        Format = row.Format,
        State = row.State == DeliveryState.Sending && row.AttemptStartedAt <= DateTimeOffset.UtcNow.AddSeconds(-15).ToUnixTimeSeconds()
            ? "unknown" : row.State.ToString().ToLowerInvariant(),
        OutboundActivityId = row.OutboundActivityId,
        ResolvedConversationId = row.ResolvedConversationId,
        TeamsStatus = row.TeamsStatus,
        TeamsCode = row.TeamsCode
    };
}
