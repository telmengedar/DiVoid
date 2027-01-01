using Backend.Extensions;
using Backend.Models.Teams;
using System.Net;
using System.Text;
using Backend.Errors.Exceptions;
using Backend.Models.Messages;
using Backend.Services.Transactions;
using Backend.Services.Users;
using Microsoft.Teams.Apps;
using Microsoft.Teams.Core;
using Microsoft.Teams.Core.Http;
using Microsoft.Teams.Core.Schema;
using Pooshit.AspNetCore.Services.Errors.Exceptions;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;

namespace Backend.Services.Teams;

/// <inheritdoc />
public sealed class TeamsReplyService : ITeamsReplyService {
    readonly IEntityManager database;
    readonly UnitOfWorkRunner units;
    readonly TeamsRoutingOptions options;
    readonly ConversationClient connector;
    readonly IHttpClientFactory httpClients;
    readonly IUserService users;
    readonly ITeamsRetentionService retention;
    readonly ILogger<TeamsReplyService> logger;

    /// <summary>Creates the original-conversation replies.</summary>
    /// <param name="database">The application database.</param>
    /// <param name="units">The unit-of-work runner.</param>
    /// <param name="options">The trusted bot configuration.</param>
    /// <param name="connector">The authenticated native Connector client.</param>
    /// <param name="httpClients">The separately bounded diagnostic HTTP client factory.</param>
    /// <param name="users">The core user checks.</param>
    /// <param name="retention">The retention cleanup.</param>
    /// <param name="logger">The application failure logger.</param>
    public TeamsReplyService(IEntityManager database, UnitOfWorkRunner units, TeamsRoutingOptions options, ConversationClient connector, IHttpClientFactory httpClients,
        IUserService users, ITeamsRetentionService retention, ILogger<TeamsReplyService> logger) {
        this.database = database;
        this.units = units;
        this.options = options;
        this.connector = connector;
        this.httpClients = httpClients;
        this.users = users;
        this.retention = retention;
        this.logger = logger;
    }

    /// <inheritdoc />
    public async Task<MessageReplyReceipt> GetAsync(long callerId, long messageId) => Receipt(await AuthorizedOrigin(callerId, messageId));

    /// <inheritdoc />
    public async Task<MessageReplyDiagnosis> DiagnoseAsync(long callerId, long messageId, CancellationToken cancellationToken) {
        TeamsMessageOrigin origin = await AuthorizedOrigin(callerId, messageId);
        cancellationToken.ThrowIfCancellationRequested();
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using HttpClient http = httpClients.CreateClient("TeamsConnectorDiagnosis");
        MessageReplyDiagnosis result = new();
        Uri route = new(Rest.Path(new Uri(origin.ServiceUrl).ToString().TrimEnd('/'), "v3", "conversations",
            Uri.EscapeDataString(origin.ConversationId), "members"));
        using HttpClient observed = new(new TeamsConnectorDiagnosisHandler(http, route, options.BotAppId, options.CredentialTenant, result));
        ConversationClient diagnostic = new(observed);
        try {
            await diagnostic.GetConversationMembersAsync(origin.ConversationId, new Uri(origin.ServiceUrl),
                requestContext: new BotRequestContext { BotAppId = options.BotAppId }, cancellationToken: timeout.Token);
            result.Completed = true;
            result.ProviderCode = "absent";
            result.Reason = "connector_read_completed";
            return result;
        } catch (Exception exception) {
            TeamsOutbound.LogFailure(logger, messageId, "diagnose", exception);
            return DiagnoseFailure(exception, cancellationToken.IsCancellationRequested, result);
        }
    }

    /// <inheritdoc />
    public async Task<MessageReplyReceipt> ReplyAsync(long callerId, long messageId, MessageReplyBody reply, CancellationToken cancellationToken) {
        TeamsMessageOrigin origin = await AuthorizedOrigin(callerId, messageId);
        if (reply?.Format == "file") throw TeamsOutbound.SendError(HttpStatusCode.BadRequest, "invalid-body", "Files require an explicit reply UUID.");
        string hash = ReplyHash(reply);
        if (origin.ReplyState == DeliveryState.Sent) {
            if (origin.ReplyBodyHash != hash)
                throw new MessageReplyException(HttpStatusCode.Conflict, "reply_conflict", "A different final reply has already been accepted.");
            return Receipt(origin);
        }
        if (origin.ReplyState is DeliveryState.Sending or DeliveryState.Unknown)
            throw new MessageReplyException(HttpStatusCode.Conflict, "reply_outcome_unknown",
                "A reply is in progress or its external outcome is unknown. Inspect reply status; do not resend.");
        MessageActivityInput payload = ReplyPayload(origin, reply);
        cancellationToken.ThrowIfCancellationRequested();
        long? started = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        DeliveryState sending = DeliveryState.Sending;
        long claimed = await database.Update<TeamsMessageOrigin>()
            .Set(route => route.ReplyState == sending, route => route.ReplyBodyHash == hash,
                route => route.ReplyAttemptStartedAt == started, route => route.ErrorCategory == null)
            .Where(route => route.MessageId == messageId && route.RecipientId == callerId &&
                (route.ReplyState == DeliveryState.Pending || route.ReplyState == DeliveryState.Failed)).ExecuteAsync();
        if (claimed == 0)
            throw new MessageReplyException(HttpStatusCode.Conflict, "reply_in_progress", "Another reply attempt owns this message. Inspect reply status.");
        string outbound = await SendReplyAsync(origin, payload, FormattedReply(reply), cancellationToken, (state, category, activityId) =>
            database.Update<TeamsMessageOrigin>()
                .Set(route => route.ReplyState == state, route => route.ErrorCategory == category,
                    route => route.OutboundActivityId == activityId)
                .Where(route => route.MessageId == messageId).ExecuteAsync());
        origin.ReplyState = DeliveryState.Sent;
        origin.OutboundActivityId = outbound;
        return Receipt(origin);
    }

    /// <inheritdoc />
    public async Task<MessageReplyDetails> GetReplyAsync(long callerId, long messageId, Guid replyId) {
        await AuthorizedOrigin(callerId, messageId);
        return await ReadReplyAsync(callerId, messageId, replyId);
    }

    /// <inheritdoc />
    public async Task<MessageReplyDetails> ReadReplyAsync(long callerId, long messageId, Guid replyId) {
        string key = TeamsPersistence.ReplyKey(replyId);
        TeamsMessageReply reply = await database.Load<TeamsMessageReply>()
            .Where(row => row.MessageId == messageId && row.ReplyId == key).ExecuteEntityAsync();
        if (reply == null)
            throw new NotFoundException<Message>(messageId);
        MessageReplyDetails receipt = Receipt(reply);
        receipt.File = await TeamsFileRows.FileReceiptAsync(database, callerId, messageId, replyId);
        return receipt;
    }

    /// <inheritdoc />
    public async Task<MessageReplyDetails> CreateReplyAsync(long callerId, long messageId, Guid replyId, MessageReplyBody reply, CancellationToken cancellationToken) {
        TeamsMessageOrigin origin = await AuthorizedOrigin(callerId, messageId);
        string key = TeamsPersistence.ReplyKey(replyId);
        if (await TeamsFileRows.LoadFile(database, callerId, messageId, replyId) != null)
            throw TeamsOutbound.SendError(HttpStatusCode.Conflict, "file-conflict", "The UUID identifies a staged file operation.");
        string hash = ReplyHash(reply);
        bool formatted = FormattedReply(reply);
        if (formatted) {
            TeamsMessageReply saved = await database.Load<TeamsMessageReply>()
                .Where(row => row.MessageId == messageId && row.ReplyId == key).ExecuteEntityAsync();
            if (saved != null && saved.BodyHash != hash)
                throw new MessageReplyException(HttpStatusCode.Conflict, "reply_conflict", "This reply UUID already identifies a different payload.");
            if (saved?.State == DeliveryState.Sent)
                return Receipt(saved);
        }
        MessageActivityInput payload = formatted ? ReplyPayload(origin, reply) : null;
        cancellationToken.ThrowIfCancellationRequested();
        (TeamsMessageOrigin origin, TeamsMessageReply reply, bool send) claim;
        try {
            claim = await ClaimReplyAsync(callerId, messageId, key, hash, true);
        } catch (Exception exception) when (UnitOfWorkRunner.IsUniqueViolation(exception)) {
            claim = await ClaimReplyAsync(callerId, messageId, key, hash, false);
        }
        if (!claim.send)
            return Receipt(claim.reply);
        long? started = claim.reply.AttemptStartedAt;
        payload ??= ReplyPayload(claim.origin, reply);
        string outbound = await SendReplyAsync(claim.origin, payload, formatted, cancellationToken, (state, category, activityId) =>
            database.Update<TeamsMessageReply>()
                .Set(row => row.State == state, row => row.ErrorCategory == category, row => row.OutboundActivityId == activityId)
                .Where(row => row.MessageId == messageId && row.ReplyId == key && row.BodyHash == hash &&
                    row.State == DeliveryState.Sending && row.AttemptStartedAt == started).ExecuteAsync(), key);
        claim.reply.State = DeliveryState.Sent;
        claim.reply.OutboundActivityId = outbound;
        return Receipt(claim.reply);
    }

    /// <inheritdoc />
    public async Task<TeamsMessageOrigin> AuthorizedOrigin(long callerId, long messageId, Transaction transaction = null) {
        if (!options.Enabled || callerId <= 0)
            throw new NotFoundException<Message>(messageId);
        if (transaction == null)
            await retention.CleanupAsync();
        return await FindOrigin(callerId, messageId, transaction) ?? throw new NotFoundException<Message>(messageId);
    }

    /// <inheritdoc />
    public async Task<bool> HoldsOriginAsync(long callerId, long messageId) {
        if (!options.Enabled || callerId <= 0)
            return false;
        if (await FindOrigin(callerId, messageId) != null)
            return true;
        await retention.CleanupAsync();
        return false;
    }

    async Task<TeamsMessageOrigin> FindOrigin(long callerId, long messageId, Transaction transaction = null) {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        TeamsMessageOrigin origin = await database.Load<TeamsMessageOrigin>()
            .Where(route => route.MessageId == messageId && route.RecipientId == callerId &&
                (route.ExpiresAt == null || route.ExpiresAt > now)).ExecuteEntityAsync(transaction);
        bool enabled = origin != null && await users.IsEnabled(callerId, transaction);
        if (origin == null || !enabled || !options.Enabled ||
            origin.BotAppId != options.BotAppId ||
            !Guid.TryParse(origin.TenantId, out Guid tenant) || tenant == Guid.Empty ||
            (options.AllowedTenantIds.Count > 0 && !options.AllowedTenantIds.Contains(tenant)) ||
            string.IsNullOrWhiteSpace(origin.ConversationId) || string.IsNullOrWhiteSpace(origin.ActivityId) ||
            string.IsNullOrWhiteSpace(origin.BotId) || string.IsNullOrWhiteSpace(origin.SenderId) ||
            !Uri.TryCreate(origin.ServiceUrl, UriKind.Absolute, out Uri url) || url.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(url.UserInfo) || !string.IsNullOrEmpty(url.Query) || !string.IsNullOrEmpty(url.Fragment))
            return null;
        return origin;
    }

    /// <inheritdoc />
    public Task<long> AddPendingReplyAsync(long messageId, string replyId, string hash, Transaction transaction) =>
        database.Insert<TeamsMessageReply>().Columns(x => x.MessageId, x => x.ReplyId, x => x.BodyHash, x => x.State)
            .Values(messageId, replyId, hash, DeliveryState.Pending).ExecuteAsync(transaction);

    /// <inheritdoc />
    public Task<long> SetFileOutcomeAsync(TeamsFileTransfer file, DeliveryState state, string activityId, string errorCode, long? started, Transaction transaction) =>
        database.Update<TeamsMessageReply>().Set(x => x.State == state, x => x.OutboundActivityId == activityId, x => x.ErrorCategory == errorCode, x => x.AttemptStartedAt == started)
            .Where(x => x.MessageId == file.MessageId && x.ReplyId == file.OperationId && x.BodyHash == file.BodyHash).ExecuteAsync(transaction);

    static bool FormattedReply(MessageReplyBody reply) => reply.Format != null || reply.Card != null || reply.Mentions != null;

    static string ReplyHash(MessageReplyBody reply) {
        ArgumentNullException.ThrowIfNull(reply);
        if (reply.File != null) throw TeamsOutbound.SendError(HttpStatusCode.BadRequest, "invalid-body", "A staged file requires a file UUID operation.");
        string body = reply.Body;
        if (!FormattedReply(reply)) {
            if (string.IsNullOrWhiteSpace(body) || new UTF8Encoding(false, true).GetByteCount(body) > 16 * 1024)
                throw new ArgumentException("A reply must contain nonblank text of at most 16 KiB UTF-8.", nameof(body));
            return TeamsPersistence.Digest(body);
        }
        string format = reply.Format ?? "markdown";
        TeamsOutbound.ValidateContent(format, body, reply.Card);
        Dictionary<string, object> fields = new() {
            ["format"] = format,
            ["body"] = body,
            ["card"] = reply.Card,
            ["mentions"] = reply.Mentions?.Select(mention => mention == null ? null : new Dictionary<string, object> {
                ["id"] = mention.Id,
                ["name"] = mention.Name
            }).ToArray()
        };
        return TeamsPersistence.Digest("teams-reply-payload/v1", Json.WriteString(TeamsOutbound.Canonical(fields).WithoutNullEntries()));
    }

    static MessageActivityInput ReplyPayload(TeamsMessageOrigin origin, MessageReplyBody reply) {
        bool formatted = FormattedReply(reply);
        MessageActivityInput activity = formatted
            ? TeamsOutbound.ContentPayload(reply.Format ?? "markdown", reply.Body, reply.Card, reply.Mentions, origin.BotId)
            : new MessageActivityInput { Text = reply.Body };
        activity.ReplyToId = origin.ActivityId;
        activity.Recipient = new ChannelAccount { Id = origin.SenderId };
        if (formatted)
            TeamsOutbound.ValidateFinalPayload(activity);
        else
            activity.Properties["from"] = new ChannelAccount { Id = origin.BotId };
        return activity;
    }

    static MessageReplyDiagnosis DiagnoseFailure(Exception exception, bool callerCancelled, MessageReplyDiagnosis result) {
        Exception[] causes = TeamsFailureDiagnostics.FailureCauses(exception).ToArray();
        HttpRequestException response = causes.OfType<HttpRequestException>().FirstOrDefault(cause => cause.StatusCode.HasValue);
        result.HttpStatus = response?.StatusCode is HttpStatusCode status ? (int)status : null;
        result.ProviderCode = "absent";
        result.Reason = causes.Any(cause => cause is OperationCanceledException) ? callerCancelled ? "cancelled" : "timeout" :
            response == null ? "request_failed" : "connector_rejected";
        if (response == null || !TeamsFailureDiagnostics.QuotesInput(response))
            return result;
        string[] codes = ["Unauthorized", "Forbidden", "InvalidToken", "InvalidAuthenticationToken", "AuthenticationFailed",
            "AuthorizationFailed", "BotNotInConversationRoster", "BotNotInConversation", "BotNotRegistered", "InvalidBotId",
            "InvalidJwtToken", "InvalidAudience", "InvalidIssuer", "TokenExpired", "BadArgument", "ServiceError"];
        int start = response.Message.IndexOf('{');
        if (start >= 0) {
            try {
                Dictionary<string, object> fields = Json.Read<Dictionary<string, object>>(response.Message[start..]);
                if (fields.TryGetValue("error", out object error) && error is Dictionary<string, object> nested)
                    fields = nested;
                if (fields.TryGetValue("code", out object raw) && raw is string code)
                    result.ProviderCode = codes.FirstOrDefault(allowed => allowed.Equals(code, StringComparison.OrdinalIgnoreCase)) ?? "unlisted_code";
            } catch (Exception) {
                result.ProviderCode = "unreadable_code";
            }
        }
        foreach ((string text, string category) in new[] {
            ("Authorization has been denied for this request", "authorization_denied_generic"),
            ("Invalid audience", "invalid_audience"), ("Invalid issuer", "invalid_issuer"),
            ("signature validation failed", "signature_validation_failed"), ("token has expired", "token_expired"),
            ("bot is not part of the conversation roster", "bot_not_in_roster"),
            ("Authorization header is missing", "authorization_header_missing"),
            ("Missing Authorization header", "authorization_header_missing"),
            ("Invalid Bot AppId", "invalid_bot_app_id"), ("bot is not registered", "bot_not_registered"),
            ("Invalid JWT token", "invalid_jwt_token") })
            if (response.Message.Contains(text, StringComparison.OrdinalIgnoreCase)) {
                result.Reason = category;
                break;
            }
        return result;
    }

    Task<(TeamsMessageOrigin origin, TeamsMessageReply reply, bool send)> ClaimReplyAsync(long callerId, long messageId, string key, string hash, bool allowInsert) =>
        units.RunAsync(async transaction => {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            long locked = await database.Update<TeamsMessageOrigin>().Set(origin => origin.RecipientId == callerId)
                .Where(origin => origin.MessageId == messageId && origin.RecipientId == callerId &&
                    (origin.ExpiresAt == null || origin.ExpiresAt > now)).ExecuteAsync(transaction);
            if (locked == 0)
                throw new NotFoundException<Message>(messageId);
            TeamsMessageOrigin origin = await AuthorizedOrigin(callerId, messageId, transaction);
            TeamsMessageReply reply = await database.Load<TeamsMessageReply>()
                .Where(row => row.MessageId == messageId && row.ReplyId == key).ExecuteEntityAsync(transaction);
            if (reply == null) {
                if (!allowInsert)
                    throw new MessageReplyException(HttpStatusCode.Conflict, "reply_in_progress", "The logical reply claim could not be confirmed. Inspect its receipt.");
                reply = new TeamsMessageReply {
                    MessageId = messageId,
                    ReplyId = key,
                    BodyHash = hash,
                    State = DeliveryState.Sending,
                    AttemptStartedAt = now
                };
                await database.Insert<TeamsMessageReply>()
                    .Columns(row => row.MessageId, row => row.ReplyId, row => row.BodyHash, row => row.State, row => row.AttemptStartedAt)
                    .Values(messageId, key, hash, reply.State, reply.AttemptStartedAt).ExecuteAsync(transaction);
                return (origin, reply, true);
            }
            if (reply.BodyHash != hash)
                throw new MessageReplyException(HttpStatusCode.Conflict, "reply_conflict", "This reply UUID already identifies different text.");
            if (reply.State == DeliveryState.Sent)
                return (origin, reply, false);
            if (reply.State != DeliveryState.Failed)
                throw new MessageReplyException(HttpStatusCode.Conflict, "reply_outcome_unknown", "This reply is in progress or uncertain. Inspect its receipt; do not resend.");
            long? previous = reply.AttemptStartedAt;
            long? started = now;
            long claimed = await database.Update<TeamsMessageReply>()
                .Set(row => row.State == DeliveryState.Sending, row => row.AttemptStartedAt == started, row => row.ErrorCategory == null)
                .Where(row => row.MessageId == messageId && row.ReplyId == key && row.BodyHash == hash &&
                    row.State == DeliveryState.Failed && row.AttemptStartedAt == previous).ExecuteAsync(transaction);
            if (claimed != 1)
                throw new MessageReplyException(HttpStatusCode.Conflict, "reply_in_progress", "Another attempt owns this logical reply. Inspect its receipt.");
            reply.State = DeliveryState.Sending;
            reply.AttemptStartedAt = started;
            return (origin, reply, true);
        });

    Task<string> SendReplyAsync(TeamsMessageOrigin origin, MessageActivityInput reply, bool formatted, CancellationToken cancellationToken,
        Func<DeliveryState, string, string, Task<long>> persist, string replyId = null) {
        Func<CancellationToken, Task<SendActivityResponse>> send = token => connector.SendActivityAsync(origin.ConversationId, reply, new Uri(origin.ServiceUrl),
            requestContext: new BotRequestContext { BotAppId = options.BotAppId }, cancellationToken: token);
        return formatted ? SendFormattedReplyAsync(send, persist, cancellationToken, origin.MessageId, replyId) :
            TeamsOutbound.SendNativeAsync(logger, send, persist, cancellationToken, origin.MessageId, replyId);
    }

    async Task<string> SendFormattedReplyAsync(Func<CancellationToken, Task<SendActivityResponse>> send,
        Func<DeliveryState, string, string, Task<long>> persist, CancellationToken cancellationToken, long messageId, string replyId) {
        TeamsSendObservation observation = new();
        TeamsSendObservation.Current.Value = observation;
        try {
            return await TeamsOutbound.SendNativeAsync(logger, send, persist, cancellationToken, messageId, replyId, observation);
        } finally {
            TeamsSendObservation.Current.Value = null;
        }
    }

    static MessageReplyDetails Receipt(TeamsMessageReply reply) => new() {
        MessageId = reply.MessageId,
        ReplyId = Guid.Parse(reply.ReplyId),
        Transport = "teams",
        State = reply.State == DeliveryState.Sending && reply.AttemptStartedAt <= DateTimeOffset.UtcNow.AddSeconds(-15).ToUnixTimeSeconds()
            ? "unknown" : reply.State.ToString().ToLowerInvariant(),
        OutboundActivityId = reply.OutboundActivityId
    };

    static MessageReplyReceipt Receipt(TeamsMessageOrigin origin) => new() {
        MessageId = origin.MessageId,
        Transport = "teams",
        State = origin.ReplyState == DeliveryState.Sending && origin.ReplyAttemptStartedAt <= DateTimeOffset.UtcNow.AddSeconds(-15).ToUnixTimeSeconds()
            ? "unknown" : origin.ReplyState.ToString().ToLowerInvariant(),
        OutboundActivityId = origin.OutboundActivityId
    };
}
