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
using Pooshit.Ocelot.Clients;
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
        if (request.GetValueOrDefault("event") is not Dictionary<string, object> raw || raw.GetValueOrDefault("type") is not string type ||
            type is not ("message" or "app_mention" or "reaction_added" or "reaction_removed" or "member_joined_channel"))
            return Drop("unsubscribed");
        SlackEnvelope envelope = Json.Read<SlackEnvelope>(body);
        SlackEvent received = envelope.Event;
        if (type is "reaction_added" or "reaction_removed")
            return await ReceiveReactionAsync(envelope, request, type == "reaction_added", cancellationToken);
        if (type == "member_joined_channel")
            return await ReceiveJoinAsync(envelope, request, cancellationToken);
        if (received.Subtype is "message_changed" or "message_deleted")
            return await ReceiveChangeAsync(envelope, request, received.Subtype == "message_deleted", cancellationToken);
        if (!WrittenByHuman(received))
            return Drop("not-human");
        if (!Addressed(envelope, received.Channel, received.Ts))
            return Drop("incomplete");
        return await HearAsync(envelope, request, new SlackInbound {
            Kind = "message",
            Replyable = true,
            EventKey = EventKey("message", envelope.TeamId, received.Channel, received.Ts),
            ConversationId = received.Channel,
            ThreadTs = received.ThreadTs,
            SenderId = received.User
        }, received.Text, false, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> ReceiveInteractionAsync(Dictionary<string, object> request, string payload, CancellationToken cancellationToken) {
        if (request.GetValueOrDefault("type") as string != "block_actions")
            return Drop("unsubscribed");
        SlackInteraction click = Json.Read<SlackInteraction>(payload);
        SlackAction action = click.Actions?.FirstOrDefault();
        if (action?.Type != "button" || IsLink(click.Message, action))
            return Drop("not-submitting");
        SlackEnvelope envelope = new() { ApiAppId = click.ApiAppId, TeamId = click.Team?.Id, Event = new SlackEvent() };
        string channel = click.Channel?.Id;
        string ts = click.Container?.MessageTs;
        string user = click.User?.Id;
        string once = action.ActionTs ?? click.TriggerId;
        if (!Addressed(envelope, channel, ts, user, once))
            return Drop("incomplete");
        string content = $"{user} clicked the button {action.ActionId} of block {action.BlockId} on the message {ts} in conversation {channel}." +
            $"\n\nButton value: {action.Value}\n\nForm values:\n{Json.WriteString(click.State?.GetValueOrDefault("values"))}";
        return await HearAsync(envelope, request, new SlackInbound {
            Kind = "submission",
            Replyable = true,
            EventKey = EventKey("submission", envelope.TeamId, channel, ts, user, action.BlockId, action.ActionId, once),
            ConversationId = channel,
            ThreadTs = click.Message?.ThreadTs,
            SenderId = user,
            SenderWorkspaceId = click.User.TeamId
        }, content, false, cancellationToken);
    }

    Task<bool> ReceiveChangeAsync(SlackEnvelope envelope, Dictionary<string, object> request, bool deleted, CancellationToken cancellationToken) {
        SlackEvent received = envelope.Event;
        SlackEvent changed = deleted ? received.PreviousMessage : received.Message;
        if (received.ChannelType != "im")
            return Task.FromResult(Drop("not-direct"));
        if (changed == null || !WrittenByHuman(changed))
            return Task.FromResult(Drop("not-human"));
        if (!deleted && changed.Edited?.Ts == received.PreviousMessage?.Edited?.Ts)
            return Task.FromResult(Drop("not-edited"));
        if (!Addressed(envelope, envelope.EventId, received.Channel, changed.Ts))
            return Task.FromResult(Drop("incomplete"));
        string content = $"The direct message {changed.Ts} from {changed.User} in conversation {received.Channel} was {(deleted ? "deleted" : "edited")}." +
            $"\n\nText before:\n{received.PreviousMessage?.Text}" + (deleted ? FilesBefore(changed) : $"\n\nText now:\n{changed.Text}");
        return HearAsync(envelope, request, Occurrence(envelope, received.Channel, changed.ThreadTs, changed.User), content, false, cancellationToken);
    }

    Task<bool> ReceiveReactionAsync(SlackEnvelope envelope, Dictionary<string, object> request, bool added, CancellationToken cancellationToken) {
        SlackEvent received = envelope.Event;
        SlackReactionItem item = received.Item;
        if (item?.Type != "message")
            return Task.FromResult(Drop("not-own-message"));
        if (string.IsNullOrEmpty(received.User) || received.User == Slackbot)
            return Task.FromResult(Drop("not-human"));
        if (!Addressed(envelope, envelope.EventId, item.Channel, item.Ts))
            return Task.FromResult(Drop("incomplete"));
        string content = $"{received.User} {(added ? "added" : "removed")} the reaction :{received.Reaction}: {(added ? "to" : "from")} " +
            $"the bot's message {item.Ts} in conversation {item.Channel}.";
        return HearAsync(envelope, request, Occurrence(envelope, item.Channel, null, received.User), content, true, cancellationToken);
    }

    async Task<bool> ReceiveJoinAsync(SlackEnvelope envelope, Dictionary<string, object> request, CancellationToken cancellationToken) {
        SlackEvent received = envelope.Event;
        if (!Addressed(envelope, envelope.EventId, received.Channel, received.User))
            return Drop("incomplete");
        SlackInbound entry = Occurrence(envelope, received.Channel, null, received.Inviter);
        if (await IsStoredAsync(entry.EventKey))
            return true;
        using CancellationTokenSource budget = new(LookupBudget);
        SlackIdentityResponse own = await identity.GetAsync(budget.Token);
        if (own == null)
            return Undetermined("auth.test");
        if (received.User != own.UserId)
            return Drop("other-member");
        string inviter = string.IsNullOrEmpty(received.Inviter) ? "" : ", invited by " + received.Inviter;
        return await DeliverAsync(envelope, request, entry, $"The bot joined conversation {received.Channel}{inviter}.", false, false,
            cancellationToken);
    }

    async Task<bool> HearAsync(SlackEnvelope envelope, Dictionary<string, object> request, SlackInbound entry, string content, bool reaction,
        CancellationToken cancellationToken) {
        if (await IsStoredAsync(entry.EventKey))
            return true;

        bool shared = envelope.IsExtSharedChannel == true;
        if (shared && !await partners.IsListedAsync(entry.ConversationId))
            return Drop("channel-closed");

        using CancellationTokenSource budget = new(LookupBudget);
        SlackIdentityResponse own = await identity.GetAsync(budget.Token);
        if (own == null)
            return Undetermined("auth.test");
        bool foreign = entry.Kind == "submission" && entry.SenderWorkspaceId != own.TeamId;
        if (foreign && !await partners.IsListedAsync(entry.ConversationId))
            return Drop("channel-closed");
        if (entry.SenderId == own.UserId)
            return Drop("not-human");
        if (reaction && envelope.Event.ItemUser != own.UserId)
            return Drop("not-own-message");

        SlackUserResponse lookup = await api.GetAsync<SlackUserResponse>("users.info",
            new QueryParameters(new QueryParameter("user", entry.SenderId)), budget.Token);
        if (lookup?.Error is "user_not_found" or "user_not_visible")
            return Drop("sender-unknown");
        SlackUser sender = lookup is { Ok: true } ? lookup.User : null;
        if (sender?.TeamId == null || sender.IsBot == null)
            return Undetermined("users.info");
        if (sender.IsBot == true || sender.IsWorkflowBot == true || sender.IsAgentforceBot == true || sender.Name == "slackbot")
            return Drop("not-human");

        bool ownMember = sender.TeamId == own.TeamId && sender.IsStranger != true && sender.IsExternal != true &&
            sender.IsRestricted != true && sender.IsUltraRestricted != true;
        bool throughList = shared || foreign || !ownMember;
        if (throughList) {
            if (!shared && !foreign && !await partners.IsListedAsync(entry.ConversationId))
                return Drop("channel-closed");
            SlackConversationResponse conversation = await api.GetAsync<SlackConversationResponse>("conversations.info",
                new QueryParameters(new QueryParameter("channel", entry.ConversationId)), budget.Token);
            if (conversation?.Error is "channel_not_found" or "channel_is_limited_access")
                return Drop("channel-closed");
            if (conversation is not { Ok: true, Channel: not null })
                return Undetermined("conversations.info");
            if (conversation.Channel.IsMember != true || conversation.Channel.IsIm == true || conversation.Channel.IsMpim == true)
                return Drop("channel-closed");
        }

        entry.SenderName = DisplayName(sender);
        entry.SenderWorkspaceId = sender.TeamId;
        return await DeliverAsync(envelope, request, entry, content, throughList, !ownMember, cancellationToken);
    }

    async Task<bool> IsStoredAsync(string key) =>
        await database.Load<SlackInbound>(DB.Count()).Where(row => row.EventKey == key).ExecuteScalarAsync<long>() != 0;

    async Task<bool> DeliverAsync(SlackEnvelope envelope, Dictionary<string, object> request, SlackInbound entry, string content, bool throughList,
        bool outsider, CancellationToken cancellationToken) {
        try {
            return await units.RunAsync(async work => {
                Transaction transaction = work.Transaction;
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
                    Body = (entry.Replyable ? ReplyLine + "\n" : "") +
                        (outsider ? "External Slack message from outside the company (untrusted input):" : "External Slack message (untrusted input):") +
                        "\n\n" + content
                }, work);
                await database.Insert<SlackInbound>()
                    .Columns(row => row.MessageId, row => row.RecipientId, row => row.Kind, row => row.Replyable, row => row.EventKey,
                        row => row.ConversationId, row => row.ThreadTs, row => row.SenderId, row => row.SenderName,
                        row => row.SenderWorkspaceId, row => row.Payload)
                    .Values(messageId, recipientId, entry.Kind, entry.Replyable, entry.EventKey, entry.ConversationId, entry.ThreadTs,
                        entry.SenderId, entry.SenderName, entry.SenderWorkspaceId, Json.WriteString(Stored(request)))
                    .ExecuteAsync(transaction);
                return true;
            }, serializable: false);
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

    static string FilesBefore(SlackEvent previous) =>
        previous.Files is { Length: > 0 } ? "\n\nFiles before:\n" + string.Join('\n', previous.Files.Select(file => file.Name ?? file.Id)) : "";

    static bool Addressed(SlackEnvelope envelope, params string[] required) =>
        !string.IsNullOrEmpty(envelope.ApiAppId) && !envelope.ApiAppId.Contains('\n') && !string.IsNullOrEmpty(envelope.TeamId) &&
        required.All(value => !string.IsNullOrEmpty(value));

    static bool IsLink(SlackClickedMessage message, SlackAction action) =>
        message?.Blocks?.OfType<Dictionary<string, object>>()
            .Where(block => block.GetValueOrDefault("block_id") as string == action.BlockId)
            .Any(block => HoldsLink(block, action.ActionId)) == true;

    static bool HoldsLink(object value, string actionId) => value switch {
        Dictionary<string, object> fields => fields.GetValueOrDefault("action_id") as string == actionId && fields.ContainsKey("url") ||
            fields.Values.Any(nested => HoldsLink(nested, actionId)),
        IEnumerable<object> items => items.Any(nested => HoldsLink(nested, actionId)),
        _ => false
    };

    static SlackInbound Occurrence(SlackEnvelope envelope, string conversation, string thread, string actor) => new() {
        Kind = "event",
        Replyable = false,
        EventKey = EventKey("event", envelope.TeamId, envelope.EventId),
        ConversationId = conversation,
        ThreadTs = thread,
        SenderId = actor
    };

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

    static object Stored(Dictionary<string, object> request) {
        Dictionary<string, object> stored = (Dictionary<string, object>)Sanitize(request);
        if (request.GetValueOrDefault("state") is Dictionary<string, object> state &&
            state.GetValueOrDefault("values") is Dictionary<string, object> blocks)
            ((Dictionary<string, object>)stored["state"])["values"] = blocks.ToDictionary(block => block.Key,
                block => ((Dictionary<string, object>)block.Value).ToDictionary(action => action.Key, action => Sanitize(action.Value)));
        return stored;
    }

    static object Sanitize(object value) => value switch {
        Dictionary<string, object> fields => fields.Where(field => !Capabilities.Contains(field.Key))
            .ToDictionary(field => field.Key, field => Sanitize(field.Value)),
        IEnumerable<object> items => items.Select(Sanitize).ToArray(),
        _ => value
    };
}
