using System.Net;
using System.Security.Cryptography;
using System.Text;
using Backend.Models.Messages;
using Backend.Models.Teams;
using Backend.Services.Messages;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;

namespace Backend.Services.Teams;

/// <summary>Uses the existing caller/send and original-origin/reply authority owners for file operations.</summary>
public sealed partial class TeamsMessageService {
    static void ValidateFileRequest(TeamsFileDescriptor file, string description, object card, object mentions, string thread = null) {
        ValidateFile(file);
        if (card != null || mentions != null || thread != null || Encoding.UTF8.GetByteCount(description ?? "") > 16384)
            throw SendError(HttpStatusCode.BadRequest, "invalid-body", "A file allows one staged descriptor and an optional plain description only.");
    }

    async Task<TeamsSendReceipt> SendFileAsync(long caller, TeamsSendRequest request, CancellationToken ct) {
        await AuthorizeFileStageAsync(caller, 0, Guid.TryParse(request.SendId, out Guid parsed) ? parsed : Guid.Empty);
        ValidateFileRequest(request.File, request.Text, request.Card, request.Mentions, request.ThreadRootActivityId);
        if (request.Target == null || string.IsNullOrWhiteSpace(request.Target.ConversationId) == string.IsNullOrWhiteSpace(request.Target.UserId))
            throw SendError(HttpStatusCode.BadRequest, "invalid-body", "Supply one known target.");
        Dictionary<string, object> fields = Json.Read<Dictionary<string, object>>(Json.WriteString(request));
        fields.Remove(nameof(TeamsSendRequest.SendId));
        string hash = Digest("teams-file-send/v1", caller.ToString(), Json.WriteString(Canonical(fields)));
        TeamsFileTransfer file = await RequiredStagedFile(caller, 0, parsed, request.File, hash);
        if (file.BodyHash != null) return await GetSendAsync(caller, parsed);
        TeamsSend route = await ResolveSend(caller, request);
        TeamsTarget target = await database.Load<TeamsTarget>().Where(x => x.Key == route.TargetKey).ExecuteEntityAsync();
        string actor = route.UserId ?? target.PersonalUserId;
        if (string.IsNullOrWhiteSpace(actor) || (route.NativeConversationId != null && target.Type != "personal"))
            throw SendError(HttpStatusCode.Conflict, "unsupported-file-target", "Native files require a qualified personal target and actor.");
        TeamsFileData data = PrepareFile(file, route, actor, request.Text, hash);
        data.AadId = (await database.Load<TeamsPerson>().Where(x => x.RecipientId == caller && x.BotAppId == route.BotAppId &&
            x.TenantId == route.TenantId && x.UserId == actor).ExecuteEntityAsync())?.AadObjectId;
        route.Key = SendKey(caller, parsed.ToString("D")); route.CallerId = caller; route.SendId = parsed.ToString("D");
        route.BodyHash = hash; route.Format = "file"; route.CreatedAt = FileNow;
        ct.ThrowIfCancellationRequested();
        try {
            await MessageService.Transact(database, async transaction => {
                await ClaimSend(route, hash, transaction);
                await database.Update<TeamsSend>().Set(x => x.State == TeamsReplyState.Pending).Where(x => x.Key == route.Key && x.BodyHash == hash).ExecuteAsync(transaction);
                await MoveFile(file, data, route.NativeConversationId == null ? "personal-pending" : "consent-pending", "ready", transaction);
                return true;
            });
        } catch (Exception exception) when (IsUniqueViolation(exception)) {
            throw SendError(HttpStatusCode.Conflict, "send-conflict", "The UUID already identifies an operation. Inspect its receipt.");
        }
        TeamsAttachmentCaptureWorker.Wake();
        return await GetSendAsync(caller, parsed);
    }

    async Task<MessageReplyDetails> ReplyFileAsync(long caller, long message, Guid id, MessageReplyBody request, CancellationToken ct) {
        TeamsMessageOrigin origin = await AuthorizedOrigin(caller, message);
        ReplyKey(id);
        ValidateFileRequest(request.File, request.Body, request.Card, request.Mentions);
        string hash = Digest("teams-file-reply/v1", caller.ToString(), message.ToString(), Json.WriteString(Canonical(new Dictionary<string, object> {
            ["format"] = "file", ["file"] = Json.Read<Dictionary<string, object>>(Json.WriteString(request.File)), ["description"] = request.Body })));
        TeamsFileTransfer file = await RequiredStagedFile(caller, message, id, request.File, hash);
        if (file.BodyHash != null) return await GetReplyAsync(caller, message, id);
        TeamsActivityObservation observation = await database.Load<TeamsActivityObservation>().Where(x => x.MessageId == message).ExecuteEntityAsync();
        Dictionary<string, object> raw = observation == null ? null : ActivityFields(observation.RawActivity);
        if ((raw?.GetValueOrDefault("conversation") as Dictionary<string, object>)?.GetValueOrDefault("conversationType") as string != "personal")
            throw SendError(HttpStatusCode.Conflict, "unsupported-file-target", "Native files require an observed personal original message.");
        TeamsSend route = new() { CallerId = caller, BotAppId = origin.BotAppId, TenantId = origin.TenantId, ServiceUrl = origin.ServiceUrl,
            BotId = origin.BotId, NativeConversationId = origin.ConversationId, ResolvedConversationId = origin.ConversationId, UserId = origin.SenderId };
        TeamsFileData data = PrepareFile(file, route, origin.SenderId, request.Body, hash);
        data.AadId = (raw.GetValueOrDefault("from") as Dictionary<string, object>)?.GetValueOrDefault("aadObjectId") as string;
        ct.ThrowIfCancellationRequested();
        try {
            await MessageService.Transact(database, async transaction => {
                await AuthorizedOrigin(caller, message, transaction);
                await database.Insert<TeamsMessageReply>().Columns(x => x.MessageId, x => x.ReplyId, x => x.BodyHash, x => x.State)
                    .Values(message, id.ToString("D"), hash, TeamsReplyState.Pending).ExecuteAsync(transaction);
                await MoveFile(file, data, "consent-pending", "ready", transaction);
                return true;
            });
        } catch (Exception exception) when (IsUniqueViolation(exception)) {
            throw SendError(HttpStatusCode.Conflict, "reply_conflict", "The UUID already identifies an operation. Inspect its receipt.");
        }
        TeamsAttachmentCaptureWorker.Wake();
        return await GetReplyAsync(caller, message, id);
    }

    async Task<TeamsFileTransfer> RequiredStagedFile(long caller, long message, Guid id, TeamsFileDescriptor descriptor, string hash) {
        TeamsFileTransfer row = await LoadFile(caller, message, id);
        if (row == null) throw SendError(HttpStatusCode.Conflict, "file-not-staged", "Stage exact file bytes under this UUID first.");
        if (!SameFile(FileState(row).File, descriptor) || (row.BodyHash != null && row.BodyHash != hash))
            throw SendError(HttpStatusCode.Conflict, "file-conflict", "The UUID identifies another immutable file request.");
        if (row.BodyHash == null && (row.Stage != "ready" || row.ExpiresAt <= FileNow))
            throw SendError(HttpStatusCode.Conflict, "file-unavailable", "This file stage is unavailable.");
        return row;
    }

    TeamsFileData PrepareFile(TeamsFileTransfer row, TeamsSend route, string actor, string description, string hash) {
        TeamsFileData data = FileState(row);
        data.Route = route; data.ActorId = actor; data.Description = description;
        data.Context = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        row.ContextHash = Digest(data.Context); row.BodyHash = hash;
        Dictionary<string, object> correlation = new() { ["correlation"] = data.Context };
        data.ConsentPayload = Json.WriteString(new Dictionary<string, object> {
            ["description"] = description ?? "", ["sizeInBytes"] = data.File.Size,
            ["acceptContext"] = correlation, ["declineContext"] = correlation });
        data.ConsentPayloadHash = Digest(NativeFilePayload(data, true).ToJson());
        return data;
    }

    async Task FileEligible(TeamsFileTransfer row, TeamsFileData data) {
        if (row.ExpiresAt <= FileNow || !options.Enabled || data.Route.BotAppId != options.BotAppId)
            throw SendError(HttpStatusCode.Conflict, "file-expired", "File authority or deadline is unavailable.");
        if (row.MessageId == 0) {
            await AuthorizeSendAsync(row.CallerId);
            await ValidateFrozenTarget(data.Route);
            TeamsTarget target = await database.Load<TeamsTarget>().Where(x => x.Key == data.Route.TargetKey).ExecuteEntityAsync();
            if (target.BotId != data.Route.BotId || target.ServiceUrl != data.Route.ServiceUrl)
                throw SendError(HttpStatusCode.Conflict, "target-unavailable", "The frozen native route is unavailable.");
            if (data.Route.NativeConversationId != null && (target.Type != "personal" || target.PersonalUserId != data.ActorId || target.ConversationId != data.Route.NativeConversationId ||
                target.BotId != data.Route.BotId || target.ServiceUrl != data.Route.ServiceUrl))
                throw SendError(HttpStatusCode.Conflict, "target-unavailable", "The frozen personal target is unavailable.");
        } else {
            TeamsMessageOrigin origin = await AuthorizedOrigin(row.CallerId, row.MessageId);
            if (origin.SenderId != data.ActorId || origin.BotId != data.Route.BotId || origin.TenantId != data.Route.TenantId ||
                origin.ConversationId != data.Route.NativeConversationId || origin.ServiceUrl != data.Route.ServiceUrl)
                throw SendError(HttpStatusCode.Conflict, "target-unavailable", "The frozen original route is unavailable.");
        }
    }

    static TeamsReplyState FileLogicalState(string stage) => stage switch {
        "completed" => TeamsReplyState.Sent,
        "unknown" => TeamsReplyState.Unknown,
        "failed" or "expired" or "declined" => TeamsReplyState.Failed,
        "personal-sending" or "consent-sending" or "upload-sending" or "final-sending" => TeamsReplyState.Sending,
        _ => TeamsReplyState.Pending
    };

    async Task SaveFileOutcome(TeamsFileTransfer row, TeamsFileData data, string stage, string previous) {
        TeamsReplyState logical = FileLogicalState(stage);
        long? started = logical == TeamsReplyState.Sending ? FileNow : data.Route?.AttemptStartedAt;
        if (data.Route != null && logical == TeamsReplyState.Sending) data.Route.AttemptStartedAt = started;
        await MessageService.Transact(database, async transaction => {
            await MoveFile(row, data, stage, previous, transaction);
            TeamsReplyState state = FileLogicalState(stage);
            if (row.MessageId == 0) {
                string key = SendKey(row.CallerId, row.OperationId);
                await database.Update<TeamsSend>().Set(x => x.State == state, x => x.OutboundActivityId == data.FinalActivityId, x => x.AttemptStartedAt == started)
                    .Where(x => x.Key == key && x.BodyHash == row.BodyHash).ExecuteAsync(transaction);
            } else {
                await database.Update<TeamsMessageReply>().Set(x => x.State == state, x => x.OutboundActivityId == data.FinalActivityId, x => x.ErrorCategory == data.ErrorCode, x => x.AttemptStartedAt == started)
                    .Where(x => x.MessageId == row.MessageId && x.ReplyId == row.OperationId && x.BodyHash == row.BodyHash).ExecuteAsync(transaction);
            }
            return true;
        });
    }
}
