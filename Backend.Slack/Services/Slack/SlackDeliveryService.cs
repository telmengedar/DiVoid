using System.Net;
using System.Security.Cryptography;
using Backend.Errors.Exceptions;
using Backend.Models.Messages;
using Backend.Models.Slack;
using Backend.Services.Transactions;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;

namespace Backend.Services.Slack;

/// <inheritdoc />
public sealed class SlackDeliveryService : ISlackDeliveryService {
    static readonly TimeSpan SendLimit = TimeSpan.FromSeconds(15);
    static readonly TimeSpan StageLimit = TimeSpan.FromSeconds(100);
    static readonly HashSet<string> Rejections = new(StringComparer.Ordinal) {
        "access_denied", "accesslimited", "account_inactive", "app_access_restricted", "cannot_reply_to_message",
        "channel_not_found", "ekm_access_denied", "enterprise_is_restricted", "file_not_found", "invalid_arguments", "invalid_auth",
        "invalid_blocks", "invalid_blocks_format", "is_archived", "message_limit_exceeded", "messages_tab_disabled",
        "missing_scope", "msg_blocks_too_long", "no_permission", "no_text", "not_allowed_token_type", "not_authed",
        "not_in_channel", "org_login_required", "posting_to_channel_denied", "rate_limited", "ratelimited",
        "restricted_action", "restricted_action_non_threadable_channel", "restricted_action_read_only_channel",
        "restricted_action_thread_locked", "restricted_action_thread_only_channel", "team_access_not_granted",
        "token_expired", "token_revoked", "two_factor_setup_required"
    };
    readonly IEntityManager database;
    readonly UnitOfWorkRunner units;
    readonly ISlackWebApi api;
    readonly TimeProvider clock;
    readonly ILogger<SlackDeliveryService> logger;

    /// <summary>Creates the Slack delivery.</summary>
    /// <param name="database">The application database.</param>
    /// <param name="units">The unit-of-work runner.</param>
    /// <param name="api">The Web API.</param>
    /// <param name="clock">The source of the attempt time and time limit.</param>
    /// <param name="logger">The outcome logger.</param>
    public SlackDeliveryService(IEntityManager database, UnitOfWorkRunner units, ISlackWebApi api, TimeProvider clock,
        ILogger<SlackDeliveryService> logger) {
        this.database = database;
        this.units = units;
        this.api = api;
        this.clock = clock;
        this.logger = logger;
    }

    /// <inheritdoc />
    public Task<SlackDelivery> FindAsync(long callerId, long messageId, string sendId) => Load(callerId, messageId, sendId, null);

    /// <inheritdoc />
    public async Task<bool> IsClaimedAsync(long callerId, long messageId, string sendId) {
        SlackDelivery saved = await Load(callerId, messageId, sendId, null);
        return saved != null && saved.State != DeliveryState.Pending;
    }

    /// <inheritdoc />
    public async Task<MessageFileDescriptor> StageAsync(long callerId, long messageId, string sendId, MessageFileDescriptor file, Stream bytes,
        Func<Transaction, Task> authorize, CancellationToken cancellationToken) {
        SlackPayload.CheckFile(file);
        SlackDelivery staged = new SlackDelivery { MessageId = messageId, CallerId = callerId, SendId = sendId }.With(file);
        SlackDelivery saved = await Load(callerId, messageId, sendId, null);
        if (saved != null)
            RequireStageable(saved, staged);
        staged.FileId = await UploadAsync(staged, bytes, cancellationToken);
        try {
            await SaveStageAsync(staged, authorize, true);
        } catch (Exception exception) when (UnitOfWorkRunner.IsUniqueViolation(exception)) {
            await SaveStageAsync(staged, authorize, false);
        }
        return staged.File();
    }

    /// <inheritdoc />
    public async Task<SlackDelivery> SendAsync(SlackDelivery send, Dictionary<string, object> message, Func<Transaction, Task> authorize,
        CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        (SlackDelivery delivery, bool claimed) claim;
        try {
            claim = await ClaimAsync(send, authorize, true);
        } catch (Exception exception) when (UnitOfWorkRunner.IsUniqueViolation(exception)) {
            claim = await ClaimAsync(send, authorize, false);
        }
        if (!claim.claimed)
            return claim.delivery;
        return await AttemptAsync(claim.delivery, message, cancellationToken);
    }

    /// <inheritdoc />
    public string StateOf(SlackDelivery delivery) =>
        delivery.State == DeliveryState.Sending && delivery.AttemptStartedAt <= Now() - (long)SendLimit.TotalSeconds
            ? "unknown" : delivery.State.ToString().ToLowerInvariant();

    long Now() => clock.GetUtcNow().ToUnixTimeSeconds();

    static string Noun(SlackDelivery delivery) => delivery.MessageId == 0 ? "send" : "reply";

    Task<SlackDelivery> Load(long callerId, long messageId, string sendId, Transaction transaction) =>
        database.Load<SlackDelivery>()
            .Where(row => row.CallerId == callerId && row.MessageId == messageId && row.SendId == sendId)
            .ExecuteEntityAsync(transaction);

    Task<(SlackDelivery, bool)> ClaimAsync(SlackDelivery send, Func<Transaction, Task> authorize, bool allowInsert) =>
        units.RunAsync<(SlackDelivery, bool)>(async transaction => {
            await authorize(transaction);
            long? started = Now();
            SlackDelivery delivery = await Load(send.CallerId, send.MessageId, send.SendId, transaction);
            if (delivery == null) {
                if (!allowInsert)
                    throw InProgress(send);
                if (send.FileName != null)
                    throw new MessageReplyException(HttpStatusCode.Conflict, "file_not_staged", "Stage the file bytes under this UUID first.");
                await database.Insert<SlackDelivery>()
                    .Columns(row => row.MessageId, row => row.CallerId, row => row.SendId, row => row.ConversationId,
                        row => row.ThreadTs, row => row.BodyHash, row => row.State, row => row.AttemptStartedAt)
                    .Values(send.MessageId, send.CallerId, send.SendId, send.ConversationId, send.ThreadTs, send.BodyHash,
                        DeliveryState.Sending, started)
                    .ExecuteAsync(transaction);
                send.State = DeliveryState.Sending;
                send.AttemptStartedAt = started;
                return (send, true);
            }
            long claimed;
            if (delivery.State == DeliveryState.Pending) {
                if (!delivery.HasFileOf(send))
                    throw Conflicting(send);
                claimed = await database.Update<SlackDelivery>()
                    .Set(row => row.State == DeliveryState.Sending, row => row.AttemptStartedAt == started,
                        row => row.BodyHash == send.BodyHash, row => row.ConversationId == send.ConversationId,
                        row => row.ThreadTs == send.ThreadTs)
                    .Where(row => row.CallerId == send.CallerId && row.MessageId == send.MessageId && row.SendId == send.SendId &&
                        row.State == DeliveryState.Pending)
                    .ExecuteAsync(transaction);
            } else {
                if (delivery.BodyHash != send.BodyHash)
                    throw Conflicting(send);
                if (delivery.State == DeliveryState.Sent)
                    return (delivery, false);
                if (delivery.State != DeliveryState.Failed)
                    throw new MessageReplyException(HttpStatusCode.Conflict, $"{Noun(send)}_outcome_unknown",
                        $"This {Noun(send)} is in progress or its outcome is unknown. Inspect its receipt; do not resend.");
                claimed = await database.Update<SlackDelivery>()
                    .Set(row => row.State == DeliveryState.Sending, row => row.AttemptStartedAt == started, row => row.ErrorCode == null)
                    .Where(row => row.CallerId == send.CallerId && row.MessageId == send.MessageId && row.SendId == send.SendId &&
                        row.State == DeliveryState.Failed)
                    .ExecuteAsync(transaction);
            }
            if (claimed != 1)
                throw InProgress(send);
            return (await Load(send.CallerId, send.MessageId, send.SendId, transaction), true);
        });

    async Task<string> UploadAsync(SlackDelivery staged, Stream bytes, CancellationToken cancellationToken) {
        using CancellationTokenSource timeout = new(StageLimit, clock);
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        bool limited = false;
        int? retryAfter = null;
        SlackUploadTarget target = await api.GetAsync<SlackUploadTarget>("files.getUploadURLExternal",
            new QueryParameters(new QueryParameter("filename", staged.FileName), new QueryParameter("length", staged.FileSize.ToString())),
            limit.Token, seconds => {
                limited = true;
                retryAfter = seconds;
            });
        if (limited)
            throw new SlackSendException(HttpStatusCode.TooManyRequests, $"{Noun(staged)}_rate_limited",
                "Slack is rate limiting; the file was not staged.") { SlackCode = "ratelimited", RetryAfter = retryAfter };
        if (target is not { Ok: true, UploadUrl: not null, FileId: not null })
            throw NotStaged(staged, target?.Error);

        using IncrementalHash digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using SlackUploadStream content = new(bytes, staged.File(), digest, limit.Token);
        bool accepted = false;
        try {
            using HttpResponseMessage response = await api.UploadAsync(target.UploadUrl, content, staged.FileSize.GetValueOrDefault(), limit.Token);
            accepted = response.IsSuccessStatusCode;
            if (!accepted)
                logger.LogWarning("event=slack.upload.status messageId={MessageId} status={Status}", staged.MessageId, (int)response.StatusCode);
        } catch (Exception exception) {
            logger.LogWarning("event=slack.upload.failed messageId={MessageId} exception={Exception}", staged.MessageId, exception.GetType().Name);
        }
        if (content.Refuted)
            throw new MessageReplyException(HttpStatusCode.BadRequest, "invalid-file",
                "The bytes do not have the declared size and SHA256; the file was not staged.");
        if (!accepted || !content.Verified)
            throw NotStaged(staged, null);
        return target.FileId;
    }

    Task<bool> SaveStageAsync(SlackDelivery staged, Func<Transaction, Task> authorize, bool allowInsert) =>
        units.RunAsync(async transaction => {
            await authorize(transaction);
            SlackDelivery saved = await Load(staged.CallerId, staged.MessageId, staged.SendId, transaction);
            if (saved == null) {
                if (!allowInsert)
                    throw InProgress(staged);
                await database.Insert<SlackDelivery>()
                    .Columns(row => row.MessageId, row => row.CallerId, row => row.SendId, row => row.State, row => row.FileName,
                        row => row.FileType, row => row.FileSize, row => row.FileSha256, row => row.FileId)
                    .Values(staged.MessageId, staged.CallerId, staged.SendId, DeliveryState.Pending, staged.FileName,
                        staged.FileType, staged.FileSize, staged.FileSha256, staged.FileId)
                    .ExecuteAsync(transaction);
                return true;
            }
            RequireStageable(saved, staged);
            long held = await database.Update<SlackDelivery>()
                .Set(row => row.FileId == staged.FileId)
                .Where(row => row.CallerId == staged.CallerId && row.MessageId == staged.MessageId && row.SendId == staged.SendId &&
                    (row.State == DeliveryState.Pending || row.State == DeliveryState.Failed))
                .ExecuteAsync(transaction);
            if (held != 1)
                throw Claimed(staged);
            return true;
        });

    static void RequireStageable(SlackDelivery saved, SlackDelivery staged) {
        if (saved.State is not (DeliveryState.Pending or DeliveryState.Failed))
            throw Claimed(staged);
        if (!saved.HasFileOf(staged))
            throw Conflicting(staged);
    }

    static MessageReplyException Claimed(SlackDelivery delivery) => new(HttpStatusCode.Conflict, "file_claimed",
        $"This {Noun(delivery)} is already claimed; its file cannot be staged again. Inspect its receipt.");

    static MessageReplyException Conflicting(SlackDelivery delivery) => new(HttpStatusCode.Conflict, $"{Noun(delivery)}_conflict",
        $"This {Noun(delivery)} UUID already identifies a different payload.");

    static SlackSendException NotStaged(SlackDelivery delivery, string slackCode) => new(HttpStatusCode.BadGateway,
        $"{Noun(delivery)}_unavailable", "Slack did not take the file; nothing was sent. Stage it again under the same UUID.") {
        SlackCode = slackCode
    };

    async Task<SlackDelivery> AttemptAsync(SlackDelivery delivery, Dictionary<string, object> message, CancellationToken cancellationToken) {
        DeliveryState state = DeliveryState.Unknown;
        string code = null;
        string timestamp = null;
        int? retryAfter = null;
        bool limited = false;
        bool file = delivery.FileId != null;
        try {
            using CancellationTokenSource timeout = new(SendLimit, clock);
            using CancellationTokenSource attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            using HttpResponseMessage response = await api.PostAsync(file ? "files.completeUploadExternal" : "chat.postMessage",
                file ? SlackPayload.Completion(delivery, message) : SlackPayload.Request(delivery.ConversationId, delivery.ThreadTs, message),
                attempt.Token);
            if (response.StatusCode == HttpStatusCode.TooManyRequests) {
                limited = true;
                state = DeliveryState.Failed;
                code = "ratelimited";
                retryAfter = (int?)response.Headers.RetryAfter?.Delta?.TotalSeconds;
            } else if (response.IsSuccessStatusCode) {
                SlackPostResponse answer = Json.Read<SlackPostResponse>(await response.Content.ReadAsStringAsync(attempt.Token));
                code = answer?.Error;
                if (answer is { Ok: true } && (file ? answer.Files is [{ Id.Length: > 0 }, ..] : !string.IsNullOrEmpty(answer.Ts))) {
                    state = DeliveryState.Sent;
                    timestamp = answer.Ts;
                } else if (answer is { Ok: false } && code != null && Rejections.Contains(code))
                    state = DeliveryState.Failed;
            } else
                logger.LogWarning("event=slack.send.status messageId={MessageId} status={Status}", delivery.MessageId, (int)response.StatusCode);
        } catch (Exception exception) {
            logger.LogWarning("event=slack.send.failed messageId={MessageId} exception={Exception}", delivery.MessageId, exception.GetType().Name);
        }

        try {
            await database.Update<SlackDelivery>()
                .Set(row => row.State == state, row => row.SlackTs == timestamp, row => row.ErrorCode == code)
                .Where(row => row.CallerId == delivery.CallerId && row.MessageId == delivery.MessageId && row.SendId == delivery.SendId &&
                    row.State == DeliveryState.Sending && row.AttemptStartedAt == delivery.AttemptStartedAt)
                .ExecuteAsync();
        } catch (Exception exception) {
            logger.LogError(exception, "event=slack.send.receipt.failed messageId={MessageId} state={State}", delivery.MessageId, state);
            throw new SlackSendException(HttpStatusCode.BadGateway, $"{Noun(delivery)}_outcome_unknown",
                $"The receipt of this {Noun(delivery)} could not be saved. Inspect Slack; do not resend.");
        }

        if (state == DeliveryState.Sent) {
            delivery.State = state;
            delivery.SlackTs = timestamp;
            delivery.ErrorCode = null;
            return delivery;
        }
        logger.LogWarning("event=slack.send.unconfirmed messageId={MessageId} state={State} error={Error}", delivery.MessageId, state, code);
        if (limited)
            throw new SlackSendException(HttpStatusCode.TooManyRequests, $"{Noun(delivery)}_rate_limited",
                "Slack is rate limiting; nothing was posted. An explicit retry is permitted later.") { SlackCode = code, RetryAfter = retryAfter };
        if (state == DeliveryState.Failed)
            throw new SlackSendException(HttpStatusCode.BadGateway, $"{Noun(delivery)}_failed",
                $"Slack rejected the {Noun(delivery)}; an explicit retry is permitted.") { SlackCode = code };
        throw new SlackSendException(HttpStatusCode.BadGateway, $"{Noun(delivery)}_outcome_unknown",
            $"Slack did not confirm the {Noun(delivery)} and it may have been posted. Inspect Slack; do not resend.") { SlackCode = code };
    }

    static MessageReplyException InProgress(SlackDelivery delivery) => new(HttpStatusCode.Conflict, $"{Noun(delivery)}_in_progress",
        $"Another attempt owns this {Noun(delivery)}. Inspect its receipt.");
}
