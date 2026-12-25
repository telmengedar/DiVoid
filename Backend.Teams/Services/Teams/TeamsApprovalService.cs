using System.Net;
using System.Text;
using Backend.Models.Auth;
using Backend.Models.Teams;
using Backend.Services.Transactions;
using Backend.Services.Users;
using Microsoft.Teams.Apps;
using Microsoft.Teams.Core;
using Microsoft.Teams.Core.Http;
using Microsoft.Teams.Core.Schema;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Tokens;
using Backend.Models.Messages;

namespace Backend.Services.Teams;

/// <inheritdoc />
public sealed class TeamsApprovalService : ITeamsApprovalService {
    readonly IEntityManager database;
    readonly UnitOfWorkRunner units;
    readonly TeamsRoutingOptions options;
    readonly TeamsApprovalOptions approvalOptions;
    readonly TimeProvider approvalTime;
    readonly ITeamsSendService sends;
    readonly IUserService users;
    readonly ConversationClient connector;
    readonly ILogger<TeamsApprovalService> logger;

    /// <summary>Creates the approval bridge.</summary>
    /// <param name="database">The application database.</param>
    /// <param name="units">The unit-of-work runner.</param>
    /// <param name="options">The trusted bot configuration.</param>
    /// <param name="approvalOptions">The protected approval bindings.</param>
    /// <param name="approvalTime">The native approval clock.</param>
    /// <param name="sends">The claimed send receipts.</param>
    /// <param name="users">The core user checks.</param>
    /// <param name="connector">The authenticated native Connector client.</param>
    /// <param name="logger">The application failure logger.</param>
    public TeamsApprovalService(IEntityManager database, UnitOfWorkRunner units, TeamsRoutingOptions options, TeamsApprovalOptions approvalOptions,
        TimeProvider approvalTime, ITeamsSendService sends, IUserService users, ConversationClient connector, ILogger<TeamsApprovalService> logger) {
        this.database = database;
        this.units = units;
        this.options = options;
        this.approvalOptions = approvalOptions;
        this.approvalTime = approvalTime;
        this.sends = sends;
        this.users = users;
        this.connector = connector;
        this.logger = logger;
    }

    /// <inheritdoc />
    public async Task<TeamsApprovalView> RegisterApproval(string body, CancellationToken ct) {
        TeamsApprovalRegistration manifest = TeamsApprovalCodec.Parse(body, ApprovalNow);
        TeamsApprovalBinding configured = approvalOptions.Binding;
        if (manifest.RealmId != configured.RealmId || manifest.ApproverBindingId != configured.ApproverBindingId ||
            manifest.ApproverBindingRevision != configured.ApproverBindingRevision)
            throw TeamsApprovalCodec.Error(HttpStatusCode.Forbidden, "approval_forbidden");
        string hash = TeamsApprovalCodec.RegistrationHash(manifest);
        await CleanupApprovals();
        TeamsApprovalRequest saved = await TeamsPersistence.ObserveTransaction(units, async work => {
            Transaction transaction = work.Transaction;
            TeamsApprovalRequest prior = await database.Load<TeamsApprovalRequest>().Where(row => row.ApprovalId == manifest.ApprovalId).ExecuteEntityAsync(transaction);
            if (prior != null) {
                if (prior.RegistrarUserId != configured.RegistrarUserId || prior.RealmId != configured.RealmId || prior.RegistrationHash != hash)
                    throw TeamsApprovalCodec.Error(HttpStatusCode.Conflict, "approval_conflict");
                return prior;
            }
            TeamsApprovalBinding snapshot = await ApprovalBinding(transaction);
            if (snapshot == null)
                throw TeamsApprovalCodec.Error(HttpStatusCode.Conflict, "approval_invalidated");
            MessageActivityInput payload = TeamsOutbound.ContentPayload("adaptiveCard", null, TeamsApprovalCodec.Card(manifest), [], snapshot.BotId);
            TeamsOutbound.ValidateFinalPayload(payload);
            string finalCard = ((System.Text.Json.Nodes.JsonNode)payload.Attachments.Single().Content).ToJsonString();
            if (Encoding.UTF8.GetByteCount(finalCard) > 12 * 1024)
                throw TeamsApprovalCodec.Error(HttpStatusCode.RequestEntityTooLarge, "approval_card_too_large");
            TeamsApprovalRequest created = new() {
                ApprovalId = manifest.ApprovalId,
                RegistrarUserId = configured.RegistrarUserId,
                RealmId = configured.RealmId,
                RegistrationJson = Json.WriteString(manifest),
                RegistrationHash = hash,
                BindingJson = Json.WriteString(snapshot),
                BindingHash = CurrentApprovalHash,
                FinalCardJson = finalCard,
                CardHash = TeamsApprovalCodec.TextHash(finalCard),
                PayloadJson = payload.ToJson(),
                SendId = Guid.NewGuid().ToString("D"),
                ExpiresAt = manifest.ExpiresAt,
                RetainUntil = checked(manifest.ExpiresAt + 30 * 24 * 60 * 60),
                State = DeliveryState.Pending
            };
            await database.Insert<TeamsApprovalRequest>().Columns(row => row.ApprovalId, row => row.RegistrarUserId, row => row.RealmId,
                    row => row.RegistrationJson, row => row.RegistrationHash, row => row.BindingJson, row => row.BindingHash,
                    row => row.FinalCardJson, row => row.CardHash, row => row.PayloadJson, row => row.SendId, row => row.ExpiresAt,
                    row => row.RetainUntil, row => row.State)
                .Values(created.ApprovalId, created.RegistrarUserId, created.RealmId, created.RegistrationJson, created.RegistrationHash,
                    created.BindingJson, created.BindingHash, created.FinalCardJson, created.CardHash, created.PayloadJson,
                    created.SendId, created.ExpiresAt, created.RetainUntil, created.State).ExecuteAsync(transaction);
            return created;
        }, ct);
        return await ApprovalView(saved);
    }

    /// <inheritdoc />
    public async Task<TeamsApprovalView> GetApproval(string id) => await ApprovalView(await ApprovalRow(id));

    /// <inheritdoc />
    public async Task<Dictionary<string, object>> ApprovalStatus(string id) {
        TeamsApprovalRequest row = await ApprovalRow(id);
        return new Dictionary<string, object> { ["approvalId"] = id, ["state"] = ApprovalSend(row).State };
    }

    /// <inheritdoc />
    public async Task<Dictionary<string, object>> DispatchApproval(string id, CancellationToken ct) {
        TeamsApprovalRequest row = await ApprovalRow(id);
        await sends.AuthorizeSendAsync(approvalOptions.Binding.HandlerUserId);
        if (row.State == DeliveryState.Sent)
            return await ApprovalStatus(id);
        if (row.State != DeliveryState.Pending)
            throw TeamsApprovalCodec.Error(HttpStatusCode.Conflict, row.State == DeliveryState.Sending && row.AttemptStartedAt > ApprovalNow - 15
                ? "send_in_progress" : "send_outcome_unknown");
        TeamsApprovalEligibility eligibility = await ApprovalEligibility(row);
        if (!eligibility.Valid)
            throw TeamsApprovalCodec.Error(eligibility.Reason == "expired" ? HttpStatusCode.Gone : HttpStatusCode.Conflict,
                eligibility.Reason == "expired" ? "approval_expired" : "approval_invalidated");
        TeamsApprovalBinding snapshot = Json.Read<TeamsApprovalBinding>(row.BindingJson);
        CoreActivityInput payload = CoreActivityInput.FromJsonString(row.PayloadJson);
        Dictionary<string, object> wire = Json.Read<Dictionary<string, object>>(payload.ToJson());
        Dictionary<string, object> attachment = (Dictionary<string, object>)((object[])wire["attachments"]).Single();
        if (TeamsApprovalCodec.TextHash(row.FinalCardJson) != row.CardHash ||
            Json.WriteString(TeamsOutbound.Canonical(attachment["content"])) != Json.WriteString(TeamsOutbound.Canonical(Json.Read<Dictionary<string, object>>(row.FinalCardJson))))
            throw TeamsApprovalCodec.Error(HttpStatusCode.Conflict, "approval_invalidated");
        TeamsSend send = new() {
            Key = TeamsPersistence.SendKey(snapshot.HandlerUserId, row.SendId),
            CallerId = snapshot.HandlerUserId,
            SendId = row.SendId,
            ConversationId = snapshot.ConversationId,
            Format = "adaptiveCard",
            BodyHash = TeamsPersistence.Digest("teams-approval/v1", row.RegistrationHash, row.CardHash),
            CreatedAt = ApprovalNow,
            TargetKey = snapshot.TargetKey,
            BotAppId = snapshot.BotAppId,
            TenantId = snapshot.TenantId,
            ServiceUrl = snapshot.ServiceUrl,
            BotId = snapshot.BotId,
            NativeConversationId = snapshot.ConversationId,
            ResolvedConversationId = snapshot.ConversationId,
            State = DeliveryState.Pending
        };
        await units.RunAsync(async transaction => {
            if (!(await ApprovalEligibility(row, transaction)).Valid)
                throw TeamsApprovalCodec.Error(HttpStatusCode.Conflict, "approval_invalidated");
            long? started = ApprovalNow;
            long changed = await database.Update<TeamsApprovalRequest>().Set(value => value.State == DeliveryState.Sending,
                    value => value.AttemptStartedAt == started)
                .Where(value => value.ApprovalId == id && value.State == DeliveryState.Pending).ExecuteAsync(transaction);
            if (changed != 1)
                throw TeamsApprovalCodec.Error(HttpStatusCode.Conflict, "send_in_progress");
            await sends.ClaimSend(send, send.BodyHash, transaction);
            row.AttemptStartedAt = started;
            return true;
        });
        TeamsSendObservation observation = new();
        TeamsSendObservation.Current.Value = observation;
        try {
            await TeamsOutbound.SendNativeAsync(logger, token => connector.SendActivityAsync(snapshot.ConversationId, payload, new Uri(snapshot.ServiceUrl),
                    requestContext: new BotRequestContext { BotAppId = snapshot.BotAppId }, cancellationToken: token),
                (state, category, activity) => units.RunAsync(async transaction => {
                    if (state == DeliveryState.Sent && await database.Load<TeamsSend>(DB.Count()).Where(value =>
                            value.BotAppId == snapshot.BotAppId && value.TenantId == snapshot.TenantId &&
                            value.NativeConversationId == snapshot.ConversationId && value.OutboundActivityId == activity &&
                            value.State == DeliveryState.Sent).ExecuteScalarAsync<long>(transaction) != 0)
                        throw TeamsApprovalCodec.Error(HttpStatusCode.Conflict, "send_outcome_unknown");
                    long? accepted = state == DeliveryState.Sent ? ApprovalNow : null;
                    long changed = await database.Update<TeamsApprovalRequest>().Set(value => value.State == state,
                            value => value.OutboundActivityId == activity, value => value.AcceptedAt == accepted)
                        .Where(value => value.ApprovalId == id && value.State == DeliveryState.Sending &&
                            value.AttemptStartedAt == row.AttemptStartedAt).ExecuteAsync(transaction);
                    if (changed != 1)
                        throw TeamsApprovalCodec.Error(HttpStatusCode.Conflict, "send_outcome_unknown");
                    long sendChanged = await sends.SetApprovalOutcomeAsync(send, state, activity, observation.Status, observation.Code, transaction);
                    if (sendChanged != 1)
                        throw TeamsApprovalCodec.Error(HttpStatusCode.Conflict, "send_outcome_unknown");
                    return changed;
                }), ct, 0, row.SendId, observation);
        } finally {
            TeamsSendObservation.Current.Value = null;
        }
        return await ApprovalStatus(id);
    }

    /// <inheritdoc />
    public async Task<string> MatchApproval(MessageActivity activity, TeamsMessageMetadata metadata, Transaction transaction) {
        Dictionary<string, object> data = metadata.Submit.Data;
        if (data.Count != 2 || !data.TryGetValue("q", out object q) || q is not string id ||
            !data.TryGetValue("answer", out object rawAnswer) || rawAnswer is not string answer || answer is not ("yes" or "no"))
            return null;
        long now = ApprovalNow;
        TeamsApprovalRequest row = await database.Load<TeamsApprovalRequest>().Where(value => value.ApprovalId == id &&
            value.State == DeliveryState.Sent && value.ExpiresAt > now).ExecuteEntityAsync(transaction);
        if (row == null || string.IsNullOrWhiteSpace(row.OutboundActivityId) || !(await ApprovalEligibility(row, transaction)).Valid)
            return null;
        TeamsApprovalBinding snapshot = Json.Read<TeamsApprovalBinding>(row.BindingJson);
        if (activity.ChannelData.Tenant.Id != snapshot.TenantId || options.BotAppId != snapshot.BotAppId ||
            activity.Recipient.Id != snapshot.BotId || metadata.From?.Id != snapshot.FromId || metadata.From.AadObjectId != snapshot.AadObjectId ||
            activity.ServiceUrl?.OriginalString != snapshot.ServiceUrl || metadata.ConversationType != "personal" || metadata.ConversationId != snapshot.ConversationId ||
            metadata.Submit.ReplyToId != row.OutboundActivityId)
            return null;
        if (await database.Load<TeamsSend>(DB.Count()).Where(value => value.BotAppId == snapshot.BotAppId &&
                value.TenantId == snapshot.TenantId && value.NativeConversationId == snapshot.ConversationId &&
                value.OutboundActivityId == row.OutboundActivityId && value.State == DeliveryState.Sent).ExecuteScalarAsync<long>(transaction) != 1)
            return null;
        if (row.DecisionRef != null) {
            TeamsApprovalDecision prior = Json.Read<TeamsApprovalDecision>(row.DecisionJson);
            return prior.Native.ClickActivityId == activity.Id ? row.DecisionRef : null;
        }
        TeamsApprovalDecision decision = new() {
            DecisionRef = Guid.NewGuid().ToString("D"),
            Answer = answer,
            ReceivedAt = now,
            Native = new TeamsApprovalNative {
                TenantId = snapshot.TenantId,
                BotAppId = snapshot.BotAppId,
                BotId = snapshot.BotId,
                FromId = snapshot.FromId,
                AadObjectId = snapshot.AadObjectId,
                ConversationType = "personal",
                ConversationId = snapshot.ConversationId,
                ClickActivityId = activity.Id,
                ReplyToId = activity.ReplyToId
            }
        };
        string json = Json.WriteString(decision);
        long changed = await database.Update<TeamsApprovalRequest>().Set(value => value.DecisionRef == decision.DecisionRef,
                value => value.DecisionJson == json)
            .Where(value => value.ApprovalId == id && value.State == DeliveryState.Sent && value.ExpiresAt > now && value.DecisionRef == null).ExecuteAsync(transaction);
        return changed == 1 ? decision.DecisionRef : null;
    }

    /// <inheritdoc />
    public async Task<TeamsApprovalProof> ApprovalProof(string id, string decisionRef) {
        TeamsApprovalRequest row = await ApprovalRow(id);
        if (row.DecisionRef == null || row.DecisionRef != decisionRef || row.State != DeliveryState.Sent)
            throw TeamsApprovalCodec.Error(HttpStatusCode.NotFound, "approval_not_found");
        TeamsApprovalRegistration r = Json.Read<TeamsApprovalRegistration>(row.RegistrationJson);
        TeamsApprovalBinding native = Json.Read<TeamsApprovalBinding>(row.BindingJson);
        TeamsApprovalProof proof = new() {
            Version = 1,
            IssuerBindingId = native.IssuerBindingId,
            IssuerBindingRevision = native.IssuerBindingRevision,
            ApprovalId = id,
            EffectId = r.EffectId,
            RealmId = r.RealmId,
            TaskId = r.TaskId,
            RequestHash = r.RequestHash,
            PresentationHash = r.PresentationHash,
            RegistrationHash = row.RegistrationHash,
            IntentHash = r.IntentHash,
            CodeHash = r.CodeHash,
            ProfileHash = r.ProfileHash,
            AdapterRevision = r.AdapterRevision,
            TargetBindingHash = r.TargetBindingHash,
            TestBindingHash = r.TestBindingHash,
            RecordHash = r.RecordHash,
            TestReceiptHash = r.Test.ReceiptHash,
            CardHash = row.CardHash,
            ApproverBindingId = r.ApproverBindingId,
            ApproverBindingRevision = r.ApproverBindingRevision,
            ExpiresAt = row.ExpiresAt,
            Send = ApprovalSend(row),
            Eligibility = await ApprovalEligibility(row),
            Decision = Json.Read<TeamsApprovalDecision>(row.DecisionJson)
        };
        if (Encoding.UTF8.GetByteCount(Json.WriteString(proof)) > 16 * 1024)
            throw TeamsApprovalCodec.Error(HttpStatusCode.Conflict, "approval_invalidated");
        return proof;
    }

    long ApprovalNow => approvalTime.GetUtcNow().ToUnixTimeSeconds();

    string CurrentApprovalHash => TeamsApprovalCodec.TextHash(Json.WriteString(approvalOptions.Binding));

    async Task<TeamsApprovalBinding> ApprovalBinding(Transaction transaction = null) {
        TeamsApprovalBinding current = approvalOptions.Binding;
        if (!approvalOptions.Enabled || !options.Enabled || current.BotAppId != options.BotAppId ||
            current.CredentialTenant != options.CredentialTenant || !await sends.MaySendAsync(current.HandlerUserId, transaction))
            return null;
        foreach ((long userId, long keyId, string permission) in new[] {
            (current.RegistrarUserId, current.RegistrarApiKeyId, "write"),
            (current.VerifierUserId, current.VerifierApiKeyId, "read"),
            (current.HandlerUserId, current.HandlerApiKeyId, "write") }) {
            ApiKey key = await database.Load<ApiKey>().Where(row => row.Id == keyId && row.UserId == userId && row.Enabled).ExecuteEntityAsync(transaction);
            if (key == null || (key.ExpiresAt.HasValue && key.ExpiresAt.Value <= approvalTime.GetUtcNow().UtcDateTime) ||
                !(Json.Read<string[]>(key.Permissions) ?? []).Contains(permission) ||
                !await users.IsEnabled(userId, transaction))
                return null;
        }
        string tenant = current.TenantId;
        string conversation = current.ConversationId;
        TeamsTarget target = await database.Load<TeamsTarget>().Where(row => row.BotAppId == current.BotAppId &&
            row.TenantId == tenant && row.RecipientId == current.HandlerUserId && row.ConversationId == conversation).ExecuteEntityAsync(transaction);
        if (target == null || target.Installed != true || target.Type != "personal" ||
            target.PersonalUserId != current.FromId || target.BotId != current.BotId ||
            !Uri.TryCreate(target.ServiceUrl, UriKind.Absolute, out Uri url) || url.Scheme != "https" ||
            !string.IsNullOrEmpty(url.UserInfo) || !string.IsNullOrEmpty(url.Query) || !string.IsNullOrEmpty(url.Fragment))
            return null;
        TeamsPerson person = await database.Load<TeamsPerson>().Where(row => row.BotAppId == current.BotAppId &&
            row.TenantId == tenant && row.RecipientId == current.HandlerUserId && row.UserId == current.FromId).ExecuteEntityAsync(transaction);
        if (person?.AadObjectId != current.AadObjectId)
            return null;
        TeamsApprovalBinding result = Json.Read<TeamsApprovalBinding>(Json.WriteString(current));
        result.ServiceUrl = target.ServiceUrl;
        result.TargetKey = target.Key;
        return result;
    }

    async Task<TeamsApprovalEligibility> ApprovalEligibility(TeamsApprovalRequest row, Transaction transaction = null) {
        long now = ApprovalNow;
        string reason = "eligible";
        if (now >= row.ExpiresAt)
            reason = "expired";
        else if (row.BindingHash != CurrentApprovalHash)
            reason = "binding_changed";
        else {
            TeamsApprovalBinding current = await ApprovalBinding(transaction);
            if (current == null || Json.WriteString(current) != row.BindingJson)
                reason = "binding_invalidated";
        }
        return new TeamsApprovalEligibility { Valid = reason == "eligible", CheckedAt = now, Reason = reason };
    }

    async Task<TeamsApprovalRequest> ApprovalRow(string id) {
        long now = ApprovalNow;
        TeamsApprovalRequest row = await database.Load<TeamsApprovalRequest>().Where(value => value.ApprovalId == id &&
            value.RealmId == approvalOptions.Binding.RealmId && value.RegistrarUserId == approvalOptions.Binding.RegistrarUserId &&
            value.RetainUntil > now).ExecuteEntityAsync();
        if (row == null)
            throw TeamsApprovalCodec.Error(HttpStatusCode.NotFound, "approval_not_found");
        return row;
    }

    async Task CleanupApprovals() {
        long now = ApprovalNow;
        List<string> ids = new();
        await foreach (TeamsApprovalRequest row in database.Load<TeamsApprovalRequest>()
            .Where(value => value.RetainUntil <= now).OrderBy(value => value.ApprovalId).Limit(32).ExecuteEntitiesAsync())
            ids.Add(row.ApprovalId);
        foreach (string id in ids)
            await database.Delete<TeamsApprovalRequest>().Where(row => row.ApprovalId == id && row.RetainUntil <= now).ExecuteAsync();
    }

    TeamsApprovalSend ApprovalSend(TeamsApprovalRequest row) => new() {
        State = row.State == DeliveryState.Pending ? "registered" :
            row.State == DeliveryState.Sending && row.AttemptStartedAt <= ApprovalNow - 15 ? "unknown" : row.State.ToString().ToLowerInvariant(),
        SendId = row.SendId,
        OutboundActivityId = row.OutboundActivityId,
        AcceptedAt = row.AcceptedAt
    };

    async Task<TeamsApprovalView> ApprovalView(TeamsApprovalRequest row) => new() {
        Registration = Json.Read<TeamsApprovalRegistration>(row.RegistrationJson),
        RegistrationHash = row.RegistrationHash,
        FinalCardJson = row.FinalCardJson,
        CardHash = row.CardHash,
        Send = ApprovalSend(row),
        Eligibility = await ApprovalEligibility(row),
        Decision = row.DecisionJson == null ? null : Json.Read<TeamsApprovalDecision>(row.DecisionJson)
    };
}
