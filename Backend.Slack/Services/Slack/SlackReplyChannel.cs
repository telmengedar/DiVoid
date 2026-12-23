using System.Net;
using Backend.Errors.Exceptions;
using Backend.Models.Messages;
using Backend.Models.Slack;
using Backend.Services.ReplyChannels;
using Backend.Services.Users;
using Pooshit.AspNetCore.Services.Errors.Exceptions;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;

namespace Backend.Services.Slack;

/// <summary>Answers the inbox messages which Slack delivered.</summary>
/// <param name="database">The application database.</param>
/// <param name="users">The core user checks.</param>
/// <param name="delivery">The sending to Slack.</param>
/// <param name="api">The conversation lookup.</param>
public sealed class SlackReplyChannel(IEntityManager database, IUserService users, ISlackDeliveryService delivery, ISlackWebApi api) : IMessageReplyChannel {
    static readonly TimeSpan LookupLimit = TimeSpan.FromSeconds(5);

    /// <inheritdoc />
    public async Task<bool> ClaimsAsync(long callerId, long messageId) => await FindOrigin(callerId, messageId) != null;

    /// <inheritdoc />
    public async Task<MessageReplyDetails> GetReplyAsync(long callerId, long messageId, Guid replyId) {
        await AuthorizedOrigin(callerId, messageId);
        SlackDelivery saved = await delivery.FindAsync(callerId, messageId, replyId.ToString("D"));
        return saved == null ? throw new NotFoundException<Message>(messageId) : Receipt(saved);
    }

    /// <inheritdoc />
    public async Task<MessageReplyDetails> SendReplyAsync(long callerId, long messageId, Guid replyId, MessageReplyBody reply,
        CancellationToken cancellationToken) {
        SlackInbound origin = await AuthorizedOrigin(callerId, messageId);
        Dictionary<string, object> message = SlackPayload.Render(reply);
        SlackDelivery send = new SlackDelivery {
            MessageId = messageId,
            CallerId = callerId,
            SendId = replyId.ToString("D"),
            BodyHash = SlackPayload.Fingerprint(reply),
            ConversationId = origin.ConversationId
        }.With(reply.File);
        if (!await delivery.IsClaimedAsync(callerId, messageId, send.SendId))
            send.ThreadTs = await ThreadOf(origin, cancellationToken);
        return Receipt(await delivery.SendAsync(send, message, transaction => LockOrigin(callerId, messageId, transaction), cancellationToken));
    }

    /// <inheritdoc />
    public async Task<MessageFileDescriptor> StageFileAsync(long callerId, long messageId, Guid replyId, MessageFileDescriptor descriptor,
        Stream bytes, CancellationToken cancellationToken) {
        await AuthorizedOrigin(callerId, messageId);
        return await delivery.StageAsync(callerId, messageId, replyId.ToString("D"), descriptor, bytes,
            transaction => LockOrigin(callerId, messageId, transaction), cancellationToken);
    }

    SlackReplyDetails Receipt(SlackDelivery send) => new() {
        MessageId = send.MessageId,
        ReplyId = Guid.Parse(send.SendId),
        Transport = "slack",
        State = delivery.StateOf(send),
        OutboundActivityId = send.SlackTs,
        SlackCode = send.ErrorCode,
        File = send.File()
    };

    async Task<SlackInbound> FindOrigin(long callerId, long messageId, Transaction transaction = null) {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        SlackInbound origin = await database.Load<SlackInbound>()
            .Where(row => row.MessageId == messageId && row.RecipientId == callerId && row.Replyable &&
                (row.ExpiresAt == null || row.ExpiresAt > now)).ExecuteEntityAsync(transaction);
        return origin != null && await users.IsEnabled(callerId, transaction) ? origin : null;
    }

    async Task<SlackInbound> AuthorizedOrigin(long callerId, long messageId, Transaction transaction = null) =>
        await FindOrigin(callerId, messageId, transaction) ?? throw new NotFoundException<Message>(messageId);

    async Task LockOrigin(long callerId, long messageId, Transaction transaction) {
        await database.Update<SlackInbound>().Set(row => row.RecipientId == callerId)
            .Where(row => row.MessageId == messageId && row.RecipientId == callerId).ExecuteAsync(transaction);
        await AuthorizedOrigin(callerId, messageId, transaction);
    }

    async Task<string> ThreadOf(SlackInbound origin, CancellationToken cancellationToken) {
        if (!string.IsNullOrEmpty(origin.ThreadTs))
            return origin.ThreadTs;
        SlackEvent received = origin.Kind == "submission"
            ? new SlackEvent { Ts = Json.Read<SlackInteraction>(origin.Payload).Container.MessageTs }
            : Json.Read<SlackEnvelope>(origin.Payload).Event;
        switch (received.ChannelType) {
            case "im" or "mpim":
                return null;
            case "channel" or "group":
                return received.Ts;
        }
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(LookupLimit);
        SlackConversationResponse answer = await api.GetAsync<SlackConversationResponse>("conversations.info",
            new QueryParameters(new QueryParameter("channel", origin.ConversationId)), limit.Token);
        if (answer is not { Ok: true, Channel: not null })
            throw new SlackSendException(HttpStatusCode.BadGateway, "reply_unavailable",
                "Slack did not describe the conversation; nothing was sent. The same reply_id may be used again.") { SlackCode = answer?.Error };
        return answer.Channel.IsIm == true || answer.Channel.IsMpim == true ? null : received.Ts;
    }
}
