using System.Net;
using Backend.Errors.Exceptions;
using Backend.Models.Messages;
using Backend.Models.Slack;
using Backend.Services.Transactions;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;

namespace Backend.Services.Slack;

/// <inheritdoc />
public sealed class SlackDeliveryService : ISlackDeliveryService {
    static readonly TimeSpan SendLimit = TimeSpan.FromSeconds(15);
    static readonly HashSet<string> Rejections = new(StringComparer.Ordinal) {
        "access_denied", "accesslimited", "account_inactive", "app_access_restricted", "cannot_reply_to_message",
        "channel_not_found", "ekm_access_denied", "enterprise_is_restricted", "invalid_arguments", "invalid_auth",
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
            if (delivery.BodyHash != send.BodyHash)
                throw new MessageReplyException(HttpStatusCode.Conflict, $"{Noun(send)}_conflict",
                    $"This {Noun(send)} UUID already identifies a different payload.");
            if (delivery.State == DeliveryState.Sent)
                return (delivery, false);
            if (delivery.State != DeliveryState.Failed)
                throw new MessageReplyException(HttpStatusCode.Conflict, $"{Noun(send)}_outcome_unknown",
                    $"This {Noun(send)} is in progress or its outcome is unknown. Inspect its receipt; do not resend.");
            long claimed = await database.Update<SlackDelivery>()
                .Set(row => row.State == DeliveryState.Sending, row => row.AttemptStartedAt == started, row => row.ErrorCode == null)
                .Where(row => row.CallerId == send.CallerId && row.MessageId == send.MessageId && row.SendId == send.SendId &&
                    row.State == DeliveryState.Failed)
                .ExecuteAsync(transaction);
            if (claimed != 1)
                throw InProgress(send);
            delivery.State = DeliveryState.Sending;
            delivery.AttemptStartedAt = started;
            return (delivery, true);
        });

    async Task<SlackDelivery> AttemptAsync(SlackDelivery delivery, Dictionary<string, object> message, CancellationToken cancellationToken) {
        DeliveryState state = DeliveryState.Unknown;
        string code = null;
        string timestamp = null;
        int? retryAfter = null;
        bool limited = false;
        try {
            using CancellationTokenSource timeout = new(SendLimit, clock);
            using CancellationTokenSource attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            using HttpResponseMessage response = await api.PostAsync("chat.postMessage",
                SlackPayload.Request(delivery.ConversationId, delivery.ThreadTs, message), attempt.Token);
            if (response.StatusCode == HttpStatusCode.TooManyRequests) {
                limited = true;
                state = DeliveryState.Failed;
                code = "ratelimited";
                retryAfter = (int?)response.Headers.RetryAfter?.Delta?.TotalSeconds;
            } else if (response.IsSuccessStatusCode) {
                SlackPostResponse answer = Json.Read<SlackPostResponse>(await response.Content.ReadAsStringAsync(attempt.Token));
                code = answer?.Error;
                if (answer is { Ok: true } && !string.IsNullOrEmpty(answer.Ts)) {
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
