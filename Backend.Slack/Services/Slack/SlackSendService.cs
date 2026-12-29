using System.Net;
using System.Text.RegularExpressions;
using Backend.Errors.Exceptions;
using Backend.Models.Messages;
using Backend.Models.Slack;
using Backend.Services.Settings;
using Backend.Services.Users;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;

namespace Backend.Services.Slack;

/// <inheritdoc />
public sealed class SlackSendService : ISlackSendService {
    static readonly TimeSpan OpeningLimit = TimeSpan.FromSeconds(5);
    readonly IUserService users;
    readonly ISlackDeliveryService delivery;
    readonly ISlackWebApi api;
    readonly ISettingStore settings;
    readonly SlackSenderSetting senderSetting;
    readonly TimeProvider clock;
    readonly ILogger<SlackSendService> logger;

    /// <summary>Creates the free sends.</summary>
    /// <param name="users">The core user checks.</param>
    /// <param name="delivery">The sending to Slack.</param>
    /// <param name="api">The opening of direct conversations.</param>
    /// <param name="settings">The stored settings.</param>
    /// <param name="senderSetting">The setting naming the allowed senders.</param>
    /// <param name="clock">The source of the opening time limit.</param>
    /// <param name="logger">The failure logger.</param>
    public SlackSendService(IUserService users, ISlackDeliveryService delivery, ISlackWebApi api, ISettingStore settings,
        SlackSenderSetting senderSetting, TimeProvider clock, ILogger<SlackSendService> logger) {
        this.users = users;
        this.delivery = delivery;
        this.api = api;
        this.settings = settings;
        this.senderSetting = senderSetting;
        this.clock = clock;
        this.logger = logger;
    }

    /// <inheritdoc />
    public async Task AuthorizeAsync(long callerId, Transaction transaction = null) {
        long[] senders = await settings.Read(senderSetting, transaction);
        if (senders?.Contains(callerId) != true || !await users.IsEnabled(callerId, transaction))
            throw new MessageReplyException(HttpStatusCode.Forbidden, "send_forbidden", "This caller is not allowed to send freely to Slack.");
    }

    /// <inheritdoc />
    public async Task<SlackSendReceipt> SendAsync(long callerId, SlackSendRequest request, CancellationToken cancellationToken) {
        await AuthorizeAsync(callerId);
        ArgumentNullException.ThrowIfNull(request);
        if (!Guid.TryParse(request.SendId, out Guid sendId) || sendId == Guid.Empty)
            throw Invalid("sendId must be a nonzero UUID.");
        SlackSendTarget target = request.Target;
        if (target == null || (target.ConversationId == null) == (target.UserId == null) ||
            !Regex.IsMatch(target.ConversationId ?? target.UserId, target.UserId == null ? @"\A[CDG][A-Z0-9]+\z" : @"\A[UW][A-Z0-9]+\z"))
            throw Invalid("target takes exactly one Slack conversationId or one Slack userId.");
        Dictionary<string, object> message = SlackPayload.Render(request);
        SlackDelivery send = new SlackDelivery {
            CallerId = callerId,
            SendId = sendId.ToString("D"),
            BodyHash = SlackPayload.Fingerprint(request, target),
            ConversationId = target.ConversationId
        }.With(request.File);
        if (target.UserId != null && !await delivery.IsClaimedAsync(callerId, 0, send.SendId)) {
            try {
                send.ConversationId = await OpenAsync(target.UserId, cancellationToken);
            } catch (SlackSendException) {
                if (!await delivery.IsClaimedAsync(callerId, 0, send.SendId))
                    throw;
            }
        }
        return Receipt(await delivery.SendAsync(send, message, transaction => AuthorizeAsync(callerId, transaction), cancellationToken));
    }

    /// <inheritdoc />
    public async Task<MessageFileDescriptor> StageFileAsync(long callerId, Guid sendId, MessageFileDescriptor descriptor, Stream bytes,
        CancellationToken cancellationToken) {
        await AuthorizeAsync(callerId);
        if (sendId == Guid.Empty)
            throw Invalid("sendId must be a nonzero UUID.");
        return await delivery.StageAsync(callerId, 0, sendId.ToString("D"), descriptor, bytes,
            transaction => AuthorizeAsync(callerId, transaction), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<SlackSendReceipt> GetAsync(long callerId, Guid sendId) {
        await AuthorizeAsync(callerId);
        SlackDelivery saved = await delivery.FindAsync(callerId, 0, sendId.ToString("D"));
        return saved == null
            ? throw new MessageReplyException(HttpStatusCode.NotFound, "send_not_found", "No receipt exists for this caller and send ID.")
            : Receipt(saved);
    }

    SlackSendReceipt Receipt(SlackDelivery send) => new() {
        SendId = Guid.Parse(send.SendId),
        Transport = "slack",
        State = delivery.StateOf(send),
        ConversationId = send.ConversationId,
        OutboundActivityId = send.SlackTs,
        SlackCode = send.ErrorCode,
        File = send.File()
    };

    async Task<string> OpenAsync(string userId, CancellationToken cancellationToken) {
        SlackConversationResponse answer = null;
        HttpStatusCode? status = null;
        int? retryAfter = null;
        try {
            using CancellationTokenSource timeout = new(OpeningLimit, clock);
            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            using HttpResponseMessage response = await api.PostAsync("conversations.open",
                new Dictionary<string, object> { ["users"] = userId }, limit.Token);
            status = response.StatusCode;
            retryAfter = (int?)response.Headers.RetryAfter?.Delta?.TotalSeconds;
            if (response.IsSuccessStatusCode)
                answer = Json.Read<SlackConversationResponse>(await response.Content.ReadAsStringAsync(limit.Token));
        } catch (Exception exception) {
            logger.LogWarning("event=slack.open.failed exception={Exception}", exception.GetType().Name);
        }
        if (answer is { Ok: true } && !string.IsNullOrEmpty(answer.Channel?.Id))
            return answer.Channel.Id;
        logger.LogWarning("event=slack.open.refused status={Status} error={Error}", (int?)status, answer?.Error);
        if (status == HttpStatusCode.TooManyRequests)
            throw new SlackSendException(HttpStatusCode.TooManyRequests, "send_rate_limited",
                "Slack is rate limiting; this request sent nothing. Repeat it with the same sendId later.") {
                SlackCode = "ratelimited",
                RetryAfter = retryAfter
            };
        throw new SlackSendException(HttpStatusCode.BadGateway, "send_unavailable",
            "Slack did not open the conversation; this request sent nothing. Repeat it with the same sendId.") { SlackCode = answer?.Error };
    }

    static MessageReplyException Invalid(string text) => new(HttpStatusCode.BadRequest, "invalid-body", text);
}
