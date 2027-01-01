using Backend.Extensions;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Backend.Models.Messages;
using Backend.Models.Teams;
using Backend.Services.ReplyChannels;
using Backend.Services.Transactions;
using Microsoft.Teams.Apps;
using Microsoft.Teams.Apps.Schema;
using Microsoft.Teams.Core;
using Microsoft.Teams.Core.Http;
using Microsoft.Teams.Core.Schema;
using Pooshit.Http;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;

namespace Backend.Services.Teams;

/// <inheritdoc />
public sealed class TeamsFileTransferService : ITeamsFileTransferService {
    /// <summary>Local single-PUT compatibility ceiling: 191 times 320 KiB, below 60 MiB.</summary>
    public const long MaxFileSendBytes = FileStageEnvelope.MaxFileBytes;

    readonly IEntityManager database;
    readonly UnitOfWorkRunner units;
    readonly TeamsRoutingOptions options;
    readonly ConversationClient connector;
    readonly IHttpService fileUploads;
    readonly ITeamsSendService sends;
    readonly ITeamsReplyService replies;
    readonly ITeamsIngestService ingest;
    readonly ILogger<TeamsFileTransferService> logger;

    /// <summary>Creates the outbound file transfer.</summary>
    /// <param name="database">The application database.</param>
    /// <param name="units">The unit-of-work runner.</param>
    /// <param name="options">The trusted bot configuration.</param>
    /// <param name="connector">The authenticated native Connector client.</param>
    /// <param name="fileUploads">The qualified tokenless file-write HTTP service.</param>
    /// <param name="sends">The send receipts and routes.</param>
    /// <param name="replies">The reply receipts and origins.</param>
    /// <param name="ingest">The consent callback observation.</param>
    /// <param name="logger">The application failure logger.</param>
    public TeamsFileTransferService(IEntityManager database, UnitOfWorkRunner units, TeamsRoutingOptions options, ConversationClient connector,
        [FromKeyedServices("TeamsFileUpload")] IHttpService fileUploads, ITeamsSendService sends, ITeamsReplyService replies, ITeamsIngestService ingest,
        ILogger<TeamsFileTransferService> logger) {
        this.database = database;
        this.units = units;
        this.options = options;
        this.connector = connector;
        this.fileUploads = fileUploads;
        this.sends = sends;
        this.replies = replies;
        this.ingest = ingest;
        this.logger = logger;
    }

    /// <inheritdoc />
    public async Task AuthorizeFileStageAsync(long callerId, long messageId, Guid operationId) {
        if (messageId == 0) {
            if (operationId == Guid.Empty || operationId.ToString("D")[14] != '4' || "89ab".IndexOf(operationId.ToString("D")[19]) < 0)
                throw TeamsOutbound.SendError(HttpStatusCode.BadRequest, "invalid-body", "A saved UUIDv4 is required.");
            await sends.AuthorizeSendAsync(callerId);
        } else {
            TeamsPersistence.ReplyKey(operationId);
            await replies.AuthorizedOrigin(callerId, messageId);
        }
    }

    /// <inheritdoc />
    public async Task<TeamsFileReceipt> StageFileAsync(long callerId, long messageId, Guid operationId,
        MessageFileDescriptor descriptor, Stream bytes, CancellationToken ct) {
        await AuthorizeFileStageAsync(callerId, messageId, operationId);
        ValidateFile(descriptor);
        TeamsFileTransfer row = await TeamsFileRows.LoadFile(database, callerId, messageId, operationId);
        if (row != null) {
            if (!SameFile(TeamsFileRows.FileState(row).File, descriptor)) throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "file-conflict", "The UUID already identifies another file.");
            if (row.Stage == "staging") throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "file-staging", "Another staging attempt owns this UUID.");
            if (row.ExpiresAt <= FileNow) throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "file-expired", "The staged operation has expired.");
            await VerifyFileStream(descriptor, bytes, null, ct);
            return TeamsFileRows.FileReceipt(row);
        }
        TeamsFileData data = new() { File = descriptor };
        row = new() {
            Key = TeamsFileRows.FileKey(callerId, messageId, operationId),
            CallerId = callerId,
            MessageId = messageId,
            OperationId = operationId.ToString("D"),
            Stage = "staging",
            AttemptId = Guid.NewGuid().ToString("N"),
            LeaseUntil = FileNow + 115,
            ExpiresAt = FileNow + FileRetentionSeconds,
            Data = Json.WriteString(data)
        };
        if (messageId != 0) {
            TeamsMessageOrigin origin = await replies.AuthorizedOrigin(callerId, messageId);
            if (origin.ExpiresAt.HasValue) row.ExpiresAt = Math.Min(row.ExpiresAt, origin.ExpiresAt.Value);
        }
        try {
            await database.Insert<TeamsFileTransfer>().Columns(x => x.Key, x => x.CallerId, x => x.MessageId, x => x.OperationId,
                x => x.Stage, x => x.AttemptId, x => x.LeaseUntil, x => x.ExpiresAt, x => x.Data)
                .Values(row.Key, callerId, messageId, row.OperationId, row.Stage, row.AttemptId, row.LeaseUntil, row.ExpiresAt, row.Data).ExecuteAsync();
        } catch (Exception exception) when (UnitOfWorkRunner.IsUniqueViolation(exception)) {
            throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "file-staging", "Another staging attempt owns this UUID.");
        }
        try {
            data.Chunks = await VerifyFileStream(descriptor, bytes, async (ordinal, chunk, token) => {
                token.ThrowIfCancellationRequested();
                await units.RunAsync(async transaction => {
                    long held = await database.Update<TeamsFileTransfer>().Set(x => x.LeaseUntil == row.LeaseUntil)
                        .Where(x => x.Key == row.Key && x.Stage == "staging" && x.AttemptId == row.AttemptId && x.ExpiresAt > FileNow && x.LeaseUntil > FileNow).ExecuteAsync(transaction);
                    if (held != 1) throw new IOException("File staging claim is unavailable.");
                    string key = TeamsPersistence.Digest(row.Key, row.AttemptId, ordinal.ToString());
                    await database.Insert<TeamsFileChunk>().Columns(x => x.Key, x => x.OwnerKey, x => x.AttemptId, x => x.Ordinal, x => x.Bytes)
                        .Values(key, row.Key, row.AttemptId, ordinal, chunk).ExecuteAsync(transaction);
                    return true;
                });
            }, ct);
            await AuthorizeFileStageAsync(callerId, messageId, operationId);
            await MoveFile(row, data, "ready", "staging");
            return TeamsFileRows.FileReceipt(row);
        } catch {
            data.ErrorCode = "staging-failed"; data.ErrorStage = "staging";
            await MoveFile(row, data, "failed", "staging");
            await DeleteFileChunks(row);
            throw TeamsOutbound.SendError(HttpStatusCode.BadRequest, "invalid-file", "File staging did not verify complete size and SHA256.");
        }
    }

    /// <inheritdoc />
    public async Task<TeamsSendReceipt> SendFileAsync(long caller, TeamsSendRequest request, CancellationToken ct) {
        await AuthorizeFileStageAsync(caller, 0, Guid.TryParse(request.SendId, out Guid parsed) ? parsed : Guid.Empty);
        ValidateFileRequest(request.File, request.Text, request.Card, request.Mentions, request.ThreadRootActivityId);
        if (request.Target == null || string.IsNullOrWhiteSpace(request.Target.ConversationId) == string.IsNullOrWhiteSpace(request.Target.UserId))
            throw TeamsOutbound.SendError(HttpStatusCode.BadRequest, "invalid-body", "Supply one known target.");
        Dictionary<string, object> fields = Json.Read<Dictionary<string, object>>(Json.WriteString(request));
        fields.Remove(nameof(TeamsSendRequest.SendId));
        string hash = TeamsPersistence.Digest("teams-file-send/v1", caller.ToString(), Json.WriteString(TeamsOutbound.Canonical(fields).WithoutNullEntries()));
        TeamsFileTransfer file = await RequiredStagedFile(caller, 0, parsed, request.File, hash);
        if (file.BodyHash != null) return await sends.GetSendAsync(caller, parsed);
        TeamsSend route = await sends.ResolveSend(caller, request);
        TeamsTarget target = await database.Load<TeamsTarget>().Where(x => x.Key == route.TargetKey).ExecuteEntityAsync();
        string actor = route.UserId ?? target.PersonalUserId;
        if (string.IsNullOrWhiteSpace(actor) || (route.NativeConversationId != null && target.Type != "personal"))
            throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "unsupported-file-target", "Native files require a qualified personal target and actor.");
        TeamsFileData data = PrepareFile(file, route, actor, request.Text, hash);
        data.AadId = (await database.Load<TeamsPerson>().Where(x => x.RecipientId == caller && x.BotAppId == route.BotAppId &&
            x.TenantId == route.TenantId && x.UserId == actor).ExecuteEntityAsync())?.AadObjectId;
        route.Key = TeamsPersistence.SendKey(caller, parsed.ToString("D")); route.CallerId = caller; route.SendId = parsed.ToString("D");
        route.BodyHash = hash; route.Format = "file"; route.CreatedAt = FileNow;
        ct.ThrowIfCancellationRequested();
        try {
            await units.RunAsync(async transaction => {
                await sends.ClaimFileSendAsync(route, hash, transaction);
                await MoveFile(file, data, route.NativeConversationId == null ? "personal-pending" : "consent-pending", "ready", transaction);
                return true;
            });
        } catch (Exception exception) when (UnitOfWorkRunner.IsUniqueViolation(exception)) {
            throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "send-conflict", "The UUID already identifies an operation. Inspect its receipt.");
        }
        TeamsAttachmentCaptureWorker.Wake();
        return await sends.GetSendAsync(caller, parsed);
    }

    /// <inheritdoc />
    public async Task<MessageReplyDetails> ReplyFileAsync(long caller, long message, Guid id, MessageReplyBody request, CancellationToken ct) {
        TeamsMessageOrigin origin = await replies.AuthorizedOrigin(caller, message);
        TeamsPersistence.ReplyKey(id);
        ValidateFileRequest(request.File, request.Body, request.Card, request.Mentions);
        string hash = TeamsPersistence.Digest("teams-file-reply/v1", caller.ToString(), message.ToString(), Json.WriteString(TeamsOutbound.Canonical(new Dictionary<string, object> {
            ["format"] = "file",
            ["file"] = Json.Read<Dictionary<string, object>>(Json.WriteString(request.File)),
            ["description"] = request.Body
        }).WithoutNullEntries()));
        TeamsFileTransfer file = await RequiredStagedFile(caller, message, id, request.File, hash);
        if (file.BodyHash != null) return await replies.GetReplyAsync(caller, message, id);
        TeamsActivityObservation observation = await database.Load<TeamsActivityObservation>().Where(x => x.MessageId == message).ExecuteEntityAsync();
        Dictionary<string, object> raw = observation == null ? null : TeamsContentProjection.ActivityFields(observation.RawActivity);
        if ((raw?.GetValueOrDefault("conversation") as Dictionary<string, object>)?.GetValueOrDefault("conversationType") as string != "personal")
            throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "unsupported-file-target", "Native files require an observed personal original message.");
        TeamsSend route = new() {
            CallerId = caller,
            BotAppId = origin.BotAppId,
            TenantId = origin.TenantId,
            ServiceUrl = origin.ServiceUrl,
            BotId = origin.BotId,
            NativeConversationId = origin.ConversationId,
            ResolvedConversationId = origin.ConversationId,
            UserId = origin.SenderId
        };
        TeamsFileData data = PrepareFile(file, route, origin.SenderId, request.Body, hash);
        data.AadId = (raw.GetValueOrDefault("from") as Dictionary<string, object>)?.GetValueOrDefault("aadObjectId") as string;
        ct.ThrowIfCancellationRequested();
        try {
            await units.RunAsync(async transaction => {
                await replies.AuthorizedOrigin(caller, message, transaction);
                await replies.AddPendingReplyAsync(message, id.ToString("D"), hash, transaction);
                await MoveFile(file, data, "consent-pending", "ready", transaction);
                return true;
            });
        } catch (Exception exception) when (UnitOfWorkRunner.IsUniqueViolation(exception)) {
            throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "reply_conflict", "The UUID already identifies an operation. Inspect its receipt.");
        }
        TeamsAttachmentCaptureWorker.Wake();
        return await replies.ReadReplyAsync(caller, message, id);
    }

    /// <inheritdoc />
    public async Task<int> ReceiveFileConsentAsync(TeamsActivity activity, byte[] raw, CancellationToken ct) {
        Dictionary<string, object> fields = TeamsContentProjection.ActivityFields(raw);
        int status = 400;
        if (ValidFileConsentContext(raw) && fields.GetValueOrDefault("value") is Dictionary<string, object> value &&
            FileConsentProof(value.GetValueOrDefault("context")) is string context && value.GetValueOrDefault("action") as string is "accept" or "decline") {
            string hash = TeamsPersistence.Digest(context);
            TeamsFileTransfer row = await database.Load<TeamsFileTransfer>().Where(x => x.ContextHash == hash).ExecuteEntityAsync();
            status = row == null ? 404 : await ApplyFileConsent(row, TeamsFileRows.FileState(row), fields);
        }
        string outcome = status == 200 ? "file-consent-handled" : "file-consent-rejected";
        await ingest.ObserveActivityAsync(activity, raw, status, ct, outcome);
        if (status == 200) TeamsAttachmentCaptureWorker.Wake();
        return status;
    }

    /// <inheritdoc />
    public async Task<bool> ProcessFileTransferAsync(CancellationToken ct) {
        await CleanupFileTransfers();
        long now = FileNow;
        TeamsFileTransfer row = await database.Load<TeamsFileTransfer>().Where(x =>
            x.Stage == "personal-pending" || x.Stage == "consent-pending" || x.Stage == "accepted-upload-pending" || x.Stage == "uploaded" ||
            ((x.Stage == "personal-sending" || x.Stage == "consent-sending" || x.Stage == "upload-sending" || x.Stage == "final-sending" || x.Stage == "staging") && x.LeaseUntil <= now))
            .Limit(1).ExecuteEntityAsync();
        if (row == null) return false;
        TeamsFileData data = TeamsFileRows.FileState(row);
        string previous = row.Stage;
        if (previous.EndsWith("-sending", StringComparison.Ordinal) || previous == "staging") {
            data.ErrorStage = previous; data.ErrorCode = previous == "staging" ? "staging-interrupted" : "write-outcome-unknown";
            await SaveFileOutcome(row, data, previous == "staging" ? "failed" : "unknown", previous);
            return true;
        }
        try { await FileEligible(row, data); } catch (Exception exception) when (exception is Backend.Errors.Exceptions.MessageReplyException || exception is Pooshit.AspNetCore.Services.Errors.Exceptions.NotFoundException<Message> || exception is InvalidDataException) {
            if (exception is InvalidDataException)
                logger.LogError(exception, "event=teams.file.authority.unreadable operation={Operation}", row.OperationId);
            data.ErrorStage = previous; data.ErrorCode = "authority-unavailable";
            await SaveFileOutcome(row, data, row.ExpiresAt <= now ? "expired" : "failed", previous);
            return true;
        }
        string claimed = previous == "personal-pending" ? "personal-sending" : previous == "consent-pending" ? "consent-sending" : previous == "uploaded" ? "final-sending" : "upload-sending";
        row.LeaseUntil = now + 115;
        try { await SaveFileOutcome(row, data, claimed, previous); } catch (Backend.Errors.Exceptions.MessageReplyException) { return true; }
        TeamsSendObservation observation = new();
        TeamsSendObservation ambient = TeamsSendObservation.Current.Value;
        if (claimed != "upload-sending") TeamsSendObservation.Current.Value = observation;
        try {
            if (claimed == "upload-sending") {
                await UploadFile(row, data, ct);
                data.UploadConfirmed = true;
                await SaveFileOutcome(row, data, "uploaded", claimed);
            } else {
                using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
                budget.CancelAfter(TimeSpan.FromSeconds(15));
                await FileEligible(row, data);
                if (claimed == "personal-sending") {
                    CreateConversationResponse created = await connector.CreateConversationAsync(new ConversationParameters {
                        IsGroup = false,
                        Bot = new ChannelAccount { Id = data.Route.BotId },
                        Members = [new ChannelAccount { Id = data.ActorId }],
                        TenantId = data.Route.TenantId
                    }, new Uri(data.Route.ServiceUrl), requestContext: new BotRequestContext { BotAppId = options.BotAppId }, cancellationToken: budget.Token);
                    if (string.IsNullOrWhiteSpace(created?.Id)) throw new IOException("Personal creation confirmation is missing.");
                    await sends.SavePersonalConversation(data.Route, created.Id);
                    await SaveFileOutcome(row, data, "consent-pending", claimed);
                    return true;
                }
                MessageActivityInput payload = NativeFilePayload(data, claimed == "consent-sending");
                if (claimed == "consent-sending" && TeamsPersistence.Digest(payload.ToJson()) != data.ConsentPayloadHash)
                    throw new InvalidOperationException("Consent payload mismatch.");
                SendActivityResponse sent = await connector.SendActivityAsync(data.Route.NativeConversationId, payload, new Uri(data.Route.ServiceUrl),
                    requestContext: new BotRequestContext { BotAppId = options.BotAppId }, cancellationToken: budget.Token);
                if (string.IsNullOrWhiteSpace(sent?.Id)) throw new IOException("Native file confirmation is missing.");
                if (claimed == "consent-sending") {
                    TeamsFileTransfer latest = await TeamsFileRows.LoadFile(database, row.CallerId, row.MessageId, Guid.Parse(row.OperationId));
                    if (latest.Stage != claimed || latest.AttemptId != row.AttemptId) throw new IOException("File claim changed.");
                    data.EarlyCallback = TeamsFileRows.FileState(latest).EarlyCallback;
                    row = latest;
                    data.ConsentCardActivityId = sent.Id;
                    await SaveFileOutcome(row, data, "awaiting-consent", claimed);
                    if (data.EarlyCallback != null) await ApplyFileConsent(row, data, TeamsContentProjection.ActivityFields(Convert.FromBase64String(data.EarlyCallback)));
                } else {
                    data.FinalActivityId = sent.Id;
                    await SaveFileOutcome(row, data, "completed", claimed);
                    await DeleteFileChunks(row);
                    await ClearFileCapabilities(row, data);
                }
            }
        } catch (Exception exception) {
            Exception[] causes = TeamsFailureDiagnostics.FailureCauses(exception).ToArray();
            int? status = causes.OfType<HttpRequestException>().Where(cause => cause.StatusCode.HasValue)
                .Select(cause => (int?)cause.StatusCode.Value).FirstOrDefault();
            if (causes.Any(TeamsFailureDiagnostics.QuotesInput))
                logger.LogWarning("Teams file native stage failed operation={Operation} stage={Stage} httpStatus={HttpStatus} teamsStatus={TeamsStatus} teamsCode={TeamsCode} details={Details}",
                    row.OperationId, claimed, status, observation.Status, observation.Code, string.Join("\n", causes.Select(TeamsFailureDiagnostics.MessageFreeStack)));
            else logger.LogWarning(exception, "Teams file native stage failed operation={Operation} stage={Stage} httpStatus={HttpStatus} teamsStatus={TeamsStatus} teamsCode={TeamsCode}",
                row.OperationId, claimed, status, observation.Status, observation.Code);
            TeamsFileTransfer latest = await TeamsFileRows.LoadFile(database, row.CallerId, row.MessageId, Guid.Parse(row.OperationId));
            if (latest?.Stage == claimed) {
                TeamsFileData saved = TeamsFileRows.FileState(latest);
                saved.ErrorStage = claimed;
                saved.ErrorCode = "write-outcome-unknown";
                await SaveFileOutcome(latest, saved, "unknown", claimed);
            }
        } finally {
            TeamsSendObservation.Current.Value = ambient;
        }
        return true;
    }

    const long FileRetentionSeconds = 30 * 24 * 60 * 60;

    static long FileNow => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    static void ValidateFile(MessageFileDescriptor file) {
        if (file == null || string.IsNullOrWhiteSpace(file.Name) || file.Name.Length > 200 || file.Name is "." or ".." ||
            file.Name.Any(c => char.IsControl(c) || c is '/' or '\\') ||
            !MediaTypeHeaderValue.TryParse(file.ContentType, out MediaTypeHeaderValue mime) || mime.MediaType.Contains('*') ||
            file.Size <= 0 || file.Sha256?.Length != 64 || file.Sha256.Any(c => !"0123456789abcdef".Contains(c)))
            throw TeamsOutbound.SendError(HttpStatusCode.BadRequest, "invalid-file", "Supply a basename, MIME type, positive size and lowercase SHA256.");
        if (file.Size > MaxFileSendBytes)
            throw TeamsOutbound.SendError(HttpStatusCode.RequestEntityTooLarge, "file-too-large", "The local single-PUT limit is 62586880 bytes.");
    }

    static bool SameFile(MessageFileDescriptor a, MessageFileDescriptor b) => a != null && b != null && a.Name == b.Name &&
        a.ContentType == b.ContentType && a.Size == b.Size && a.Sha256 == b.Sha256;

    static async Task<int> VerifyFileStream(MessageFileDescriptor file, Stream stream, Func<int, byte[], CancellationToken, Task> write, CancellationToken ct) {
        using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(100));
        return (await TeamsPrivateChunkWriter.CopyAsync(stream, MaxFileSendBytes, file.Size, file.Sha256, write, budget.Token)).chunks;
    }

    Task<long> DeleteFileChunks(TeamsFileTransfer row) => database.Delete<TeamsFileChunk>().Where(x => x.OwnerKey == row.Key).ExecuteAsync();

    async Task MoveFile(TeamsFileTransfer row, TeamsFileData data, string stage, string previous, Transaction transaction = null) {
        string serialized = Json.WriteString(data);
        long now = FileNow;
        long changed = await database.Update<TeamsFileTransfer>().Set(x => x.Stage == stage, x => x.Data == serialized,
            x => x.BodyHash == row.BodyHash, x => x.ContextHash == row.ContextHash, x => x.LeaseUntil == row.LeaseUntil)
            .Where(x => x.Key == row.Key && x.Stage == previous && x.AttemptId == row.AttemptId && x.Data == row.Data && (previous != "staging" || stage == "failed" || x.LeaseUntil > now)).ExecuteAsync(transaction);
        if (changed != 1) throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "file-state-conflict", "Another operation owns this file stage.");
        row.Stage = stage; row.Data = serialized;
    }

    static void ValidateFileRequest(MessageFileDescriptor file, string description, object card, object mentions, string thread = null) {
        ValidateFile(file);
        if (card != null || mentions != null || thread != null || Encoding.UTF8.GetByteCount(description ?? "") > 16384)
            throw TeamsOutbound.SendError(HttpStatusCode.BadRequest, "invalid-body", "A file allows one staged descriptor and an optional plain description only.");
    }

    async Task<TeamsFileTransfer> RequiredStagedFile(long caller, long message, Guid id, MessageFileDescriptor descriptor, string hash) {
        TeamsFileTransfer row = await TeamsFileRows.LoadFile(database, caller, message, id);
        if (row == null) throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "file-not-staged", "Stage exact file bytes under this UUID first.");
        if (!SameFile(TeamsFileRows.FileState(row).File, descriptor) || (row.BodyHash != null && row.BodyHash != hash))
            throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "file-conflict", "The UUID identifies another immutable file request.");
        if (row.BodyHash == null && (row.Stage != "ready" || row.ExpiresAt <= FileNow))
            throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "file-unavailable", "This file stage is unavailable.");
        return row;
    }

    TeamsFileData PrepareFile(TeamsFileTransfer row, TeamsSend route, string actor, string description, string hash) {
        TeamsFileData data = TeamsFileRows.FileState(row);
        data.Route = route; data.ActorId = actor; data.Description = description;
        data.Context = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        row.ContextHash = TeamsPersistence.Digest(data.Context); row.BodyHash = hash;
        Dictionary<string, object> correlation = new() { ["correlation"] = data.Context };
        data.ConsentPayload = Json.WriteString(new Dictionary<string, object> {
            ["description"] = description ?? "",
            ["sizeInBytes"] = data.File.Size,
            ["acceptContext"] = correlation,
            ["declineContext"] = correlation
        });
        data.ConsentPayloadHash = TeamsPersistence.Digest(NativeFilePayload(data, true).ToJson());
        return data;
    }

    async Task FileEligible(TeamsFileTransfer row, TeamsFileData data) {
        if (row.ExpiresAt <= FileNow || !options.Enabled || data.Route.BotAppId != options.BotAppId)
            throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "file-expired", "File authority or deadline is unavailable.");
        if (row.MessageId == 0) {
            await sends.AuthorizeSendAsync(row.CallerId);
            await sends.ValidateFrozenTarget(data.Route);
            TeamsTarget target = await database.Load<TeamsTarget>().Where(x => x.Key == data.Route.TargetKey).ExecuteEntityAsync();
            if (target.BotId != data.Route.BotId || target.ServiceUrl != data.Route.ServiceUrl)
                throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "target-unavailable", "The frozen native route is unavailable.");
            if (data.Route.NativeConversationId != null && (target.Type != "personal" || target.PersonalUserId != data.ActorId || target.ConversationId != data.Route.NativeConversationId ||
                target.BotId != data.Route.BotId || target.ServiceUrl != data.Route.ServiceUrl))
                throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "target-unavailable", "The frozen personal target is unavailable.");
        } else {
            TeamsMessageOrigin origin = await replies.AuthorizedOrigin(row.CallerId, row.MessageId);
            if (origin.SenderId != data.ActorId || origin.BotId != data.Route.BotId || origin.TenantId != data.Route.TenantId ||
                origin.ConversationId != data.Route.NativeConversationId || origin.ServiceUrl != data.Route.ServiceUrl)
                throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "target-unavailable", "The frozen original route is unavailable.");
        }
    }

    static DeliveryState FileLogicalState(string stage) => stage switch {
        "completed" => DeliveryState.Sent,
        "unknown" => DeliveryState.Unknown,
        "failed" or "expired" or "declined" => DeliveryState.Failed,
        "personal-sending" or "consent-sending" or "upload-sending" or "final-sending" => DeliveryState.Sending,
        _ => DeliveryState.Pending
    };

    async Task SaveFileOutcome(TeamsFileTransfer row, TeamsFileData data, string stage, string previous) {
        DeliveryState logical = FileLogicalState(stage);
        long? started = logical == DeliveryState.Sending ? FileNow : data.Route?.AttemptStartedAt;
        if (data.Route != null && logical == DeliveryState.Sending) data.Route.AttemptStartedAt = started;
        await units.RunAsync(async transaction => {
            await MoveFile(row, data, stage, previous, transaction);
            DeliveryState state = FileLogicalState(stage);
            if (row.MessageId == 0)
                await sends.SetFileOutcomeAsync(row, state, data.FinalActivityId, started, transaction);
            else
                await replies.SetFileOutcomeAsync(row, state, data.FinalActivityId, data.ErrorCode, started, transaction);
            return true;
        });
    }

    async Task<int> ApplyFileConsent(TeamsFileTransfer row, TeamsFileData data, Dictionary<string, object> fields) {
        Dictionary<string, object> value = fields.GetValueOrDefault("value") as Dictionary<string, object>;
        string context = FileConsentProof(value?.GetValueOrDefault("context"));
        if (context == null || data.Context == null || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(context), Encoding.UTF8.GetBytes(data.Context))) return 403;
        Dictionary<string, object> from = fields.GetValueOrDefault("from") as Dictionary<string, object>;
        Dictionary<string, object> recipient = fields.GetValueOrDefault("recipient") as Dictionary<string, object>;
        Dictionary<string, object> conversation = fields.GetValueOrDefault("conversation") as Dictionary<string, object>;
        Dictionary<string, object> tenant = (fields.GetValueOrDefault("channelData") as Dictionary<string, object>)?.GetValueOrDefault("tenant") as Dictionary<string, object>;
        if (data.Route.BotAppId != options.BotAppId || from?.GetValueOrDefault("id") as string != data.ActorId ||
            recipient?.GetValueOrDefault("id") as string != data.Route.BotId ||
            conversation?.GetValueOrDefault("id") as string != data.Route.NativeConversationId || conversation?.GetValueOrDefault("conversationType") as string != "personal" ||
            !Guid.TryParse(tenant?.GetValueOrDefault("id") as string, out Guid tenantId) || tenantId.ToString("D") != data.Route.TenantId ||
            fields.GetValueOrDefault("serviceUrl") as string != data.Route.ServiceUrl ||
            (data.AadId != null && from?.GetValueOrDefault("aadObjectId") is string aad && aad != data.AadId)) return 403;
        string replyTo = fields.GetValueOrDefault("replyToId") as string;
        if (replyTo != null && data.ConsentCardActivityId != null && replyTo != data.ConsentCardActivityId) return 403;
        try { await FileEligible(row, data); } catch (Exception exception) when (exception is Backend.Errors.Exceptions.MessageReplyException || exception is Pooshit.AspNetCore.Services.Errors.Exceptions.NotFoundException<Backend.Models.Messages.Message>) { return 403; }
        string action = value.GetValueOrDefault("action") as string;
        if (action is not ("accept" or "decline")) return 400;
        if (row.Stage is not ("awaiting-consent" or "consent-sending")) return 200;
        Dictionary<string, object> upload = value.GetValueOrDefault("uploadInfo") as Dictionary<string, object>;
        if (action == "accept" && (upload == null || !QualifiedFileUrl(upload.GetValueOrDefault("uploadUrl") as string, true) ||
            !QualifiedFileUrl(upload.GetValueOrDefault("contentUrl") as string, false) || string.IsNullOrWhiteSpace(upload.GetValueOrDefault("uniqueId") as string))) return 400;
        if (row.Stage == "consent-sending") {
            if (data.EarlyCallback != null) return 200;
            data.EarlyCallback = Convert.ToBase64String(Encoding.UTF8.GetBytes(Json.WriteString(fields)));
            try { await MoveFile(row, data, row.Stage, row.Stage); } catch (Backend.Errors.Exceptions.MessageReplyException) {
                TeamsFileTransfer latest = await TeamsFileRows.LoadFile(database, row.CallerId, row.MessageId, Guid.Parse(row.OperationId));
                return await ApplyFileConsent(latest, TeamsFileRows.FileState(latest), fields);
            }
            return 200;
        }
        if (action == "accept") {
            data.UploadUrl = upload.GetValueOrDefault("uploadUrl") as string;
            data.ContentUrl = upload.GetValueOrDefault("contentUrl") as string;
            data.UniqueId = upload.GetValueOrDefault("uniqueId") as string;
            data.ProviderName = TeamsAttachmentCaptureService.SafeName(upload.GetValueOrDefault("name") as string ?? data.File.Name, 0);
            data.FileType = upload.GetValueOrDefault("fileType") as string;
            data.FileTenantId = upload.GetValueOrDefault("tenantId") as string;
        }
        data.EarlyCallback = null;
        try { await SaveFileOutcome(row, data, action == "accept" ? "accepted-upload-pending" : "declined", "awaiting-consent"); } catch (Backend.Errors.Exceptions.MessageReplyException) { return 200; }
        if (action == "decline") { await DeleteFileChunks(row); await ClearFileCapabilities(row, data); }
        return 200;
    }

    static string FileConsentProof(object context) {
        object proof = context is Dictionary<string, object> fields
            ? fields.Count == 1 ? fields.GetValueOrDefault("correlation") : null : context;
        return proof is string { Length: 43 } text ? text : null;
    }

    static bool ValidFileConsentContext(byte[] raw) {
        try {
            System.Text.Json.Utf8JsonReader reader = new(raw);
            int values = 0;
            int contexts = 0;
            while (reader.Read()) {
                if (reader.TokenType != System.Text.Json.JsonTokenType.PropertyName || reader.CurrentDepth != 1 || !reader.ValueTextEquals("value")) continue;
                ++values;
                if (!reader.Read() || reader.TokenType != System.Text.Json.JsonTokenType.StartObject) return false;
                while (reader.Read() && !(reader.TokenType == System.Text.Json.JsonTokenType.EndObject && reader.CurrentDepth == 1)) {
                    if (reader.TokenType != System.Text.Json.JsonTokenType.PropertyName || reader.CurrentDepth != 2 || !reader.ValueTextEquals("context")) continue;
                    ++contexts;
                    if (!reader.Read()) return false;
                    if (reader.TokenType == System.Text.Json.JsonTokenType.String) continue;
                    if (reader.TokenType != System.Text.Json.JsonTokenType.StartObject) return false;
                    if (!reader.Read() || reader.TokenType != System.Text.Json.JsonTokenType.PropertyName || !reader.ValueTextEquals("correlation")) return false;
                    if (!reader.Read() || reader.TokenType != System.Text.Json.JsonTokenType.String) return false;
                    if (!reader.Read() || reader.TokenType != System.Text.Json.JsonTokenType.EndObject) return false;
                }
            }
            return values == 1 && contexts == 1;
        } catch (System.Text.Json.JsonException) {
            return false;
        }
    }

    static MessageActivityInput NativeFilePayload(TeamsFileData data, bool consent) {
        MessageActivityInput payload = new() { Recipient = new ChannelAccount { Id = data.ActorId } };
        payload.Properties["from"] = new ChannelAccount { Id = data.Route.BotId };
        object content;
        if (consent) {
            content = Json.Read<Dictionary<string, object>>(data.ConsentPayload);
        } else {
            Dictionary<string, object> fields = new() { ["uniqueId"] = data.UniqueId };
            if (!string.IsNullOrWhiteSpace(data.FileType)) fields["fileType"] = data.FileType;
            content = fields;
        }
        payload.Attachments = [new TeamsAttachment {
            ContentType = new AttachmentContentType(consent ? "application/vnd.microsoft.teams.card.file.consent" : "application/vnd.microsoft.teams.card.file.info"),
            Name = consent ? data.File.Name : data.ProviderName,
            ContentUrl = consent ? null : new Uri(data.ContentUrl),
            Content = TeamsOutbound.NativeCard(content)
        }];
        TeamsOutbound.ValidateFinalPayload(payload);
        return payload;
    }

    async Task UploadFile(TeamsFileTransfer row, TeamsFileData data, CancellationToken ct) {
        await FileEligible(row, data);
        if (!QualifiedFileUrl(data.UploadUrl, true)) throw new IOException("File upload authentication is unavailable.");
        using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(100));
        using Stream stream = new TeamsAttachmentReadStream(data.File.Size, data.Chunks, async ordinal => {
            string key = TeamsPersistence.Digest(row.Key, row.AttemptId, ordinal.ToString());
            return (await database.Load<TeamsFileChunk>().Where(x => x.Key == key && x.OwnerKey == row.Key && x.AttemptId == row.AttemptId).ExecuteEntityAsync())?.Bytes;
        }, () => FileEligible(row, data));
        using HttpRequestMessage request = new(HttpMethod.Put, new Uri(data.UploadUrl, UriKind.Absolute));
        request.Content = new StreamContent(stream, 65536);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Content.Headers.ContentLength = data.File.Size;
        request.Content.Headers.ContentRange = new ContentRangeHeaderValue(0, data.File.Size - 1, data.File.Size);
        request.Options.Set(TeamsRequestCancellationHandler.Budget, budget.Token);
        using HttpResponseMessage response = await fileUploads.Send<HttpResponseMessage>(request,
            new HttpOptions { CompletionOption = HttpCompletionOption.ResponseHeadersRead, FollowRedirects = false });
        if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Created))
            throw new HttpRequestException("File PUT did not confirm completion.", null, response.StatusCode);
    }

    static bool QualifiedFileUrl(string value, bool upload) {
        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri uri) || !TeamsAttachmentNetwork.IsHttpsDns(uri) ||
            !TeamsAttachmentNetwork.UnderHost(uri.IdnHost, "sharepoint.com")) return false;
        return !upload || uri.Query.TrimStart('?').Split('&').Any(part => {
            string[] pair = part.Split('=', 2);
            return Uri.UnescapeDataString(pair[0]).Equals("tempauth", StringComparison.OrdinalIgnoreCase) && pair.Length == 2 &&
                !string.IsNullOrWhiteSpace(Uri.UnescapeDataString(pair[1]));
        });
    }

    async Task ClearFileCapabilities(TeamsFileTransfer row, TeamsFileData data) {
        data.UploadUrl = null; data.ContentUrl = null; data.EarlyCallback = null;
        data.ConsentPayload = null; data.Chunks = 0;
        await MoveFile(row, data, row.Stage, row.Stage);
    }

    async Task CleanupFileTransfers() {
        long now = FileNow;
        List<TeamsFileTransfer> rows = new();
        await foreach (TeamsFileTransfer row in database.Load<TeamsFileTransfer>().Where(x => x.ExpiresAt <= now && x.LeaseUntil != 0).Limit(64).ExecuteEntitiesAsync()) rows.Add(row);
        foreach (TeamsFileTransfer row in rows) {
            TeamsFileData data = TeamsFileRows.FileState(row);
            string previous = row.Stage;
            string stage = previous is "completed" or "unknown" or "declined" or "failed" ? previous :
                previous.EndsWith("-sending", StringComparison.Ordinal) ? "unknown" : "expired";
            if (stage == "expired") { data.ErrorCode = "file-expired"; data.ErrorStage = previous; }
            data.Context = null; data.UploadUrl = null; data.ContentUrl = null; data.EarlyCallback = null; data.ConsentPayload = null; data.Chunks = 0;
            row.ContextHash = null; row.LeaseUntil = 0;
            await SaveFileOutcome(row, data, stage, previous);
            await DeleteFileChunks(row);
        }
    }
}
