using System.Security.Cryptography;
using System.Text;
using Backend.Models.Messages;
using Backend.Models.Slack;
using Backend.Services.ChannelBindings;
using Backend.Services.Messages;
using Backend.Services.Transactions;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Tokens;

namespace Backend.Services.Slack;

/// <inheritdoc />
public sealed class SlackIngestService : ISlackIngestService {
    const string Slackbot = "USLACKBOT";
    const string ReplyLine = "To reply, use divoid_reply_message with a reply_id.";
    static readonly TimeSpan LookupBudget = TimeSpan.FromSeconds(2);
    static readonly string[] Capabilities = ["token", "response_url", "trigger_id", "permalink_public"];
    readonly IEntityManager database;
    readonly IMessageService messages;
    readonly UnitOfWorkRunner units;
    readonly IChannelRecipientBinding binding;
    readonly ISlackIdentity identity;
    readonly ISlackWebApi api;
    readonly ISlackPartnerChannels partners;
    readonly SlackOptions options;
    readonly ILogger<SlackIngestService> logger;

    /// <summary>Creates the Slack ingress.</summary>
    /// <param name="database">The application database.</param>
    /// <param name="messages">The inbox insertion service.</param>
    /// <param name="units">The unit-of-work runner.</param>
    /// <param name="binding">The protected graph resolver.</param>
    /// <param name="identity">The bot's own identity.</param>
    /// <param name="api">The sender and membership lookups.</param>
    /// <param name="partners">The open partner channels.</param>
    /// <param name="options">The app credentials.</param>
    /// <param name="logger">The drop logger.</param>
    public SlackIngestService(IEntityManager database, IMessageService messages, UnitOfWorkRunner units, IChannelRecipientBinding binding,
        ISlackIdentity identity, ISlackWebApi api, ISlackPartnerChannels partners, SlackOptions options, ILogger<SlackIngestService> logger) {
        this.database = database;
        this.messages = messages;
        this.units = units;
        this.binding = binding;
        this.identity = identity;
        this.api = api;
        this.partners = partners;
        this.options = options;
        this.logger = logger;
    }

    /// <inheritdoc />
    public async Task<bool> ReceiveAsync(Dictionary<string, object> request, string body, CancellationToken cancellationToken) {
        if (request.GetValueOrDefault("event") is not Dictionary<string, object> raw || raw.GetValueOrDefault("type") is not ("message" or "app_mention"))
            return Drop("unsubscribed");
        SlackEnvelope envelope = Json.Read<SlackEnvelope>(body);
        SlackEvent received = envelope.Event;
        if (!WrittenByHuman(received))
            return Drop("not-human");
        if (string.IsNullOrEmpty(envelope.ApiAppId) || envelope.ApiAppId.Contains('\n') || string.IsNullOrEmpty(envelope.TeamId) ||
            string.IsNullOrEmpty(received.Channel) || string.IsNullOrEmpty(received.Ts))
            return Drop("incomplete");
        string key = EventKey("message", envelope.TeamId, received.Channel, received.Ts);
        if (await database.Load<SlackInbound>(DB.Count()).Where(row => row.EventKey == key).ExecuteScalarAsync<long>() != 0)
            return true;

        bool shared = envelope.IsExtSharedChannel == true;
        if (shared && !await partners.IsListedAsync(received.Channel))
            return Drop("channel-closed");

        using CancellationTokenSource budget = new(LookupBudget);
        SlackIdentityResponse own = await identity.GetAsync(budget.Token);
        if (own == null)
            return Undetermined("auth.test");
        if (received.User == own.UserId)
            return Drop("not-human");

        SlackUserResponse lookup = await api.GetAsync<SlackUserResponse>("users.info",
            new QueryParameters(new QueryParameter("user", received.User)), budget.Token);
        if (lookup?.Error is "user_not_found" or "user_not_visible")
            return Drop("sender-unknown");
        SlackUser sender = lookup is { Ok: true } ? lookup.User : null;
        if (sender?.TeamId == null || sender.IsBot == null)
            return Undetermined("users.info");
        if (sender.IsBot == true || sender.IsWorkflowBot == true || sender.IsAgentforceBot == true || sender.Name == "slackbot")
            return Drop("not-human");

        bool ownMember = sender.TeamId == own.TeamId && sender.IsStranger != true && sender.IsExternal != true &&
            sender.IsRestricted != true && sender.IsUltraRestricted != true;
        bool throughList = shared || !ownMember;
        if (throughList) {
            if (!shared && !await partners.IsListedAsync(received.Channel))
                return Drop("channel-closed");
            SlackConversationResponse conversation = await api.GetAsync<SlackConversationResponse>("conversations.info",
                new QueryParameters(new QueryParameter("channel", received.Channel)), budget.Token);
            if (conversation?.Error is "channel_not_found" or "channel_is_limited_access")
                return Drop("channel-closed");
            if (conversation is not { Ok: true, Channel: not null })
                return Undetermined("conversations.info");
            if (conversation.Channel.IsMember != true || conversation.Channel.IsIm == true || conversation.Channel.IsMpim == true)
                return Drop("channel-closed");
        }

        return await DeliverAsync(envelope, request, key, sender, throughList, !ownMember, cancellationToken);
    }

    async Task<bool> DeliverAsync(SlackEnvelope envelope, Dictionary<string, object> request, string key, SlackUser sender, bool throughList, bool outsider,
        CancellationToken cancellationToken) {
        SlackEvent received = envelope.Event;
        try {
            return await units.RunAsync(async transaction => {
                (long RecipientId, string Tag)? target = await binding.ResolveAsync("slack-app-binding", envelope.ApiAppId,
                    "DiVoid/SlackAppBinding/v1", options.SigningSecret, transaction, cancellationToken);
                if (target == null) {
                    logger.LogWarning("event=slack.binding.unavailable");
                    return false;
                }
                (long recipientId, string tag) = target.Value;
                if (throughList && await partners.MayBeChangedByAsync(recipientId, transaction))
                    return Drop("list-untrusted");
                long messageId = await messages.Insert(0, new MessageDetails {
                    RecipientId = recipientId,
                    Subject = $"[{tag}] Slack message",
                    Body = ReplyLine + "\n" +
                        (outsider ? "External Slack message from outside the company (untrusted input):" : "External Slack message (untrusted input):") +
                        "\n\n" + received.Text
                }, transaction);
                await database.Insert<SlackInbound>()
                    .Columns(row => row.MessageId, row => row.RecipientId, row => row.Kind, row => row.Replyable, row => row.EventKey,
                        row => row.ConversationId, row => row.ThreadTs, row => row.SenderId, row => row.SenderName,
                        row => row.SenderWorkspaceId, row => row.Payload)
                    .Values(messageId, recipientId, "message", true, key, received.Channel, received.ThreadTs, received.User,
                        DisplayName(sender), sender.TeamId, Json.WriteString(Sanitize(request)))
                    .ExecuteAsync(transaction);
                return true;
            });
        } catch (Exception exception) when (UnitOfWorkRunner.IsUniqueViolation(exception)) {
            return true;
        }
    }

    bool Undetermined(string stage) {
        logger.LogWarning("event=slack.origin.undetermined stage={Stage}", stage);
        return false;
    }

    bool Drop(string category) {
        logger.LogInformation("event=slack.dropped category={Category}", category);
        return true;
    }

    static bool WrittenByHuman(SlackEvent received) =>
        !string.IsNullOrEmpty(received.User) && received.User != Slackbot && string.IsNullOrEmpty(received.BotId) &&
        received.BotProfile is not { Count: > 0 } &&
        (string.IsNullOrEmpty(received.Subtype) || received.Subtype is "file_share" or "thread_broadcast" or "me_message");

    static string EventKey(params string[] parts) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', parts))));

    static string DisplayName(SlackUser sender) {
        string label = new[] { sender.Profile?.DisplayName, sender.Profile?.RealName, sender.RealName, sender.Name }
            .FirstOrDefault(name => !string.IsNullOrWhiteSpace(name));
        if (label == null)
            return null;
        string readable = new string(label.Where(character => !char.IsControl(character)).ToArray()).Trim();
        return readable.Length <= 256 ? readable : readable[..256];
    }

    static object Sanitize(object value) => value switch {
        Dictionary<string, object> fields => fields.Where(field => !Capabilities.Contains(field.Key))
            .ToDictionary(field => field.Key, field => Sanitize(field.Value)),
        IEnumerable<object> items => items.Select(Sanitize).ToArray(),
        _ => value
    };
}
