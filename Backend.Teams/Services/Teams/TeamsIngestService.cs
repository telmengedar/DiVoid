using static Backend.Services.Teams.TeamsPublicText;
using System.Security.Cryptography;
using System.Text;
using Backend.Models.Messages;
using Backend.Models.Teams;
using Backend.Services.Messages;
using Backend.Services.Transactions;
using Microsoft.Teams.Apps;
using Microsoft.Teams.Apps.Schema;
using Microsoft.Teams.Apps.Schema.Entities;
using Microsoft.Teams.Core.Schema;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;

namespace Backend.Services.Teams;

/// <inheritdoc />
public sealed class TeamsIngestService : ITeamsIngestService {
    readonly IEntityManager database;
    readonly IMessageService messages;
    readonly UnitOfWorkRunner units;
    readonly TeamsRoutingOptions options;
    readonly ITeamsGraphBindingService binding;
    readonly ITeamsDirectoryService directory;
    readonly ITeamsApprovalService approvals;
    readonly TeamsApprovalOptions approvalOptions;
    readonly ITeamsRetentionService retention;

    /// <summary>Creates the Teams ingress.</summary>
    /// <param name="database">The application database.</param>
    /// <param name="messages">The inbox insertion service.</param>
    /// <param name="units">The unit-of-work runner.</param>
    /// <param name="options">The trusted bot configuration.</param>
    /// <param name="binding">The protected graph resolver.</param>
    /// <param name="directory">The observed targets and people.</param>
    /// <param name="approvals">The approval decisions of card answers.</param>
    /// <param name="approvalOptions">The optional protected approval bindings.</param>
    /// <param name="retention">The retention cleanup.</param>
    public TeamsIngestService(IEntityManager database, IMessageService messages, UnitOfWorkRunner units, TeamsRoutingOptions options, ITeamsGraphBindingService binding,
        ITeamsDirectoryService directory, ITeamsApprovalService approvals, TeamsApprovalOptions approvalOptions, ITeamsRetentionService retention) {
        this.database = database;
        this.messages = messages;
        this.units = units;
        this.options = options;
        this.binding = binding;
        this.directory = directory;
        this.approvals = approvals;
        this.approvalOptions = approvalOptions;
        this.retention = retention;
    }

    /// <inheritdoc />
    public async Task<long> ReceiveAsync(MessageActivity activity, CancellationToken cancellationToken, byte[] rawActivity = null) {
        cancellationToken.ThrowIfCancellationRequested();
        if (activity.From?.Id == activity.Recipient?.Id || activity.From?.BotId == options.BotAppId)
            return 0;
        await retention.CleanupAsync();
        string tenantId = Guid.Parse(activity.ChannelData.Tenant.Id).ToString("D");
        string dedup = TeamsPersistence.Digest(options.BotAppId, tenantId, activity.Conversation.Id, activity.Id);
        TeamsMessageMetadata metadata = Metadata(activity);
        metadata.Replyable = true;
        metadata.ObservationKind = "original-message";
        metadata.ProtocolOutcome = "observed";
        metadata.ActivityName = rawActivity == null ? null : TeamsContentProjection.ActivityFields(rawActivity).GetValueOrDefault("name") as string;
        if (string.IsNullOrWhiteSpace(activity.Text) && activity.Properties.TryGetValue("value", out object value) &&
            value is System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.Object } submitted)
            metadata.Submit = new TeamsSubmitMetadata {
                Data = Json.Read<Dictionary<string, object>>(submitted.GetRawText()),
                ReplyToId = activity.ReplyToId
            };
        return await TeamsPersistence.ObserveTransaction(units, async work => {
            Transaction transaction = work.Transaction;
            TeamsActivityObservation previous = rawActivity == null ? null : await database.Load<TeamsActivityObservation>()
                .Where(row => row.Key == ActivityKey(activity, rawActivity)).ExecuteEntityAsync(transaction);
            if (previous != null)
                return previous.MessageId;
            TeamsMessageOrigin original = await database.Load<TeamsMessageOrigin>()
                .Where(origin => origin.DedupKey == dedup).ExecuteEntityAsync(transaction);
            if (original != null) {
                if (original.BotAppId != options.BotAppId || original.TenantId != tenantId ||
                    original.ConversationId != activity.Conversation.Id || original.ActivityId != activity.Id)
                    throw new InvalidOperationException("Teams origin identity collision.");
                if (rawActivity != null)
                    return await SaveEvent(activity, rawActivity, 200, original.RecipientId, null, tenantId, work, original.MessageId);
                return original.MessageId;
            }
            (long recipientId, string tag) = await binding.ResolveAsync(transaction, cancellationToken);
            if (metadata.Submit != null && approvalOptions.Enabled)
                metadata.Submit.DecisionRef = await approvals.MatchApproval(activity, metadata, transaction);
            if (metadata.Submit != null && rawActivity != null)
                metadata.Submit.Data = TeamsContentProjection.ContentView(rawActivity, out _).GetValueOrDefault("value") as Dictionary<string, object>;
            long messageId = 0;
            if (rawActivity != null || !string.IsNullOrWhiteSpace(activity.Text) || metadata.Submit != null) {
                messageId = await DeliverAsync(new MessageDetails {
                    RecipientId = recipientId,
                    Subject = $"[{tag}] Teams message",
                    Body = metadata.Submit == null ? ContentBody(activity, rawActivity) :
                        "External Microsoft Teams message (untrusted input):\n\nCard answer: " + Json.WriteString(metadata.Submit.Data)
                }, PublicDisplayName(activity.From.Name), PublicMetadata(metadata), work);
                await database.Insert<TeamsMessageOrigin>()
                    .Columns(origin => origin.MessageId, origin => origin.DedupKey, origin => origin.BotAppId,
                        origin => origin.TenantId, origin => origin.RecipientId, origin => origin.ServiceUrl,
                        origin => origin.ConversationId, origin => origin.ActivityId, origin => origin.BotId,
                        origin => origin.SenderId, origin => origin.ReplyState)
                    .Values(messageId, dedup, options.BotAppId, tenantId, recipientId,
                        activity.ServiceUrl.OriginalString, activity.Conversation.Id, activity.Id,
                        activity.Recipient.Id, activity.From.Id, DeliveryState.Pending).ExecuteAsync(transaction);
                if (rawActivity != null)
                    await SaveActivity(messageId, ActivityKey(activity, rawActivity), recipientId, tenantId, activity.Type, rawActivity, true, 200, transaction, activity);
            }
            await directory.ObserveTarget(activity, metadata, recipientId, tenantId, true, transaction);
            if (messageId == 0 && rawActivity != null)
                return await SaveEvent(activity, rawActivity, 200, recipientId, tag, tenantId, work);
            return messageId;
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<long> ObserveActivityAsync(TeamsActivity activity, byte[] raw, int status, CancellationToken ct, string protocolOutcome = null) {
        await retention.CleanupAsync();
        return await TeamsPersistence.ObserveTransaction(units, async work => {
            Transaction transaction = work.Transaction;
            string key = ActivityKey(activity, raw);
            TeamsActivityObservation prior = await database.Load<TeamsActivityObservation>().Where(row => row.Key == key).ExecuteEntityAsync(transaction);
            if (prior != null)
                return prior.MessageId;
            (long recipientId, string tag) = await binding.ResolveAsync(transaction, ct);
            string tenantId = Guid.Parse(activity.ChannelData.Tenant.Id).ToString("D");
            TeamsMessageOrigin original = (activity.Type is "messageUpdate" or "messageDelete" or "messageReaction") && !string.IsNullOrWhiteSpace(activity.Id) && !string.IsNullOrWhiteSpace(activity.Conversation?.Id)
                ? await database.Load<TeamsMessageOrigin>().Where(origin => origin.DedupKey == TeamsPersistence.Digest(options.BotAppId, tenantId, activity.Conversation.Id, activity.Id) && origin.RecipientId == recipientId).ExecuteEntityAsync(transaction)
                : null;
            return await SaveEvent(activity, raw, status, recipientId, tag, tenantId, work, original?.MessageId, protocolOutcome);
        }, ct);
    }

    /// <inheritdoc />
    public Task ObserveLifecycleAsync(ConversationUpdateActivity activity, CancellationToken cancellationToken, byte[] rawActivity = null) =>
        TeamsPersistence.ObserveTransaction(units, async work => {
            Transaction transaction = work.Transaction;
            TeamsActivityObservation previous = rawActivity == null ? null : await database.Load<TeamsActivityObservation>()
                .Where(row => row.Key == ActivityKey(activity, rawActivity)).ExecuteEntityAsync(transaction);
            if (previous != null)
                return true;
            (long recipientId, string tag) = await binding.ResolveAsync(transaction, cancellationToken);
            string tenantId = Guid.Parse(activity.ChannelData.Tenant.Id).ToString("D");
            await directory.ObserveMembershipAsync(activity, Metadata(activity), recipientId, tenantId, transaction);
            if (rawActivity != null)
                await SaveEvent(activity, rawActivity, 200, recipientId, tag, tenantId, work);
            return true;
        }, cancellationToken);

    static TeamsMessageMetadata Metadata(TeamsActivity activity) {
        TeamsMessageMetadata result = new() {
            ActivityType = activity.Type,
            ConversationType = activity.Conversation?.ConversationType?.ToString(),
            ConversationId = activity.Conversation?.Id,
            ActivityId = activity.Id,
            TeamId = activity.ChannelData?.Team?.Id,
            TeamName = activity.ChannelData?.Team?.Name,
            ChannelId = activity.ChannelData?.Channel?.Id,
            ChannelName = activity.ChannelData?.Channel?.Name,
            From = Account(activity.From),
            Mentions = activity.Entities == null ? null : activity.GetMentions().Select(mention => {
                TeamsAccountMetadata account = Account(mention.Mentioned);
                return new TeamsMentionMetadata {
                    Id = account?.Id,
                    AadObjectId = account?.AadObjectId,
                    Name = account?.Name,
                    Text = mention.Text
                };
            }).ToArray(),
            Attachments = (activity as MessageActivity)?.Attachments?.Select((attachment, index) => new TeamsAttachmentMetadata {
                Index = index,
                Availability = "not-captured",
                ContentType = attachment.ContentType,
                Name = attachment.Name
            }).ToArray()
        };
#pragma warning disable ExperimentalTeamsThreading
        if (result.ConversationType == "channel")
            result.ThreadRootActivityId = activity.ChannelData?.ReplyChain?.Id;
#pragma warning restore ExperimentalTeamsThreading
        return result;
    }

    static string InboundBody(MessageActivity activity) {
        string original = "External Microsoft Teams message (untrusted input):\n\n" + activity.Text;
        QuotedReplyEntity[] quotes = activity.GetQuotedMessages().Take(9).ToArray();
        if (quotes.Length == 0) {
            if (System.Text.RegularExpressions.Regex.IsMatch(activity.Text ?? "", @"<quoted(?:\s|/?>)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant))
                return original + "\n\nQuoted message text unavailable: the inbound activity supplied no readable quote metadata.";
            return original;
        }

        StringBuilder body = new(original);
        foreach (QuotedReplyEntity quote in quotes.Take(8)) {
            QuotedReplyData data = quote.QuotedReply;
            body.Append("\n\nQuoted Teams preview (untrusted; possibly incomplete):\n");
            if (data == null || string.IsNullOrWhiteSpace(data.MessageId) || string.IsNullOrWhiteSpace(data.Preview) || data.IsReplyDeleted == true) {
                body.Append("Quoted message text unavailable: the inbound activity supplied no readable preview or the quote was deleted.");
                continue;
            }
            if (data.Preview.Length > 16 * 1024) {
                body.Append("Quoted message text unavailable: the supplied preview exceeds the size limit.");
                continue;
            }
            string label = NormalizeDisplayName(data.SenderName);
            if (label != null && !label.Equals("Display Name", StringComparison.OrdinalIgnoreCase))
                body.Append("Quoted author display label (untrusted): ").Append(label).Append('\n');
            body.Append(data.Preview);
        }
        if (quotes.Length > 8)
            body.Append("\n\nAdditional quoted messages omitted: the inbound activity exceeds the quote count limit.");
        return body.ToString();
    }

    static string NormalizeDisplayName(string label) {
        if (string.IsNullOrWhiteSpace(label))
            return null;

        for (int index = 0; index < label.Length; ++index) {
            char character = label[index];
            if (char.IsControl(character) || character is '\u2028' or '\u2029')
                return null;
            if (char.IsSurrogate(character)) {
                if (!char.IsSurrogatePair(label, index))
                    return null;
                ++index;
            }
        }

        string trimmed = label.Trim();
        return trimmed.Length <= 256 ? trimmed : null;
    }

    static TeamsAccountMetadata Account(ChannelAccount account) {
        if (account == null)
            return null;
        TeamsChannelAccount native = TeamsChannelAccount.FromChannelAccount(account);
        return new TeamsAccountMetadata { Id = native.Id, AadObjectId = native.AadObjectId, Name = native.Name };
    }

    string ActivityKey(TeamsActivity activity, byte[] raw) {
        Dictionary<string, object> fields = TeamsContentProjection.ActivityFields(raw);
        string conversationId = (fields.GetValueOrDefault("conversation") as Dictionary<string, object>)?.GetValueOrDefault("id") as string;
        return TeamsPersistence.Digest(options.BotAppId, Guid.Parse(activity.ChannelData.Tenant.Id).ToString("D"), conversationId ?? "", Convert.ToHexString(SHA256.HashData(raw)));
    }

    static TeamsMessageMetadata PublicMetadata(TeamsMessageMetadata metadata) {
        Dictionary<string, object> fields = Json.Read<Dictionary<string, object>>(Json.WriteString(metadata));
        object safe = TeamsContentProjection.PublicContent(fields, "", new List<TeamsContentOmission>(), false);
        return Json.Read<TeamsMessageMetadata>(Json.WriteString(safe));
    }

    static string PublicDisplayName(string label) {
        string normalized = NormalizeDisplayName(label);
        return normalized == null ? null : PublicText(normalized, "/from/name", new List<TeamsContentOmission>());
    }

    static string ContentBody(MessageActivity activity, byte[] raw) {
        if (raw == null)
            return InboundBody(activity);
        Dictionary<string, object> fields = TeamsContentProjection.ContentView(raw, out _);
        StringBuilder body = new("External Microsoft Teams message (untrusted input):\n\n");
        body.Append(TeamsContentProjection.ReadableContent(fields));
        string original = InboundBody(activity);
        string prefix = "External Microsoft Teams message (untrusted input):\n\n" + activity.Text;
        if (original.Length > prefix.Length)
            body.Append(PublicText(original[prefix.Length..], "/quotedPreview", new List<TeamsContentOmission>()));
        if (body.ToString().Trim() == "External Microsoft Teams message (untrusted input):")
            body.Append("Supplied rich content or attachments; inspect the retained Teams activity and attachment index.");
        return body.ToString();
    }

    async Task<long> SaveActivity(long messageId, string key, long recipientId, string tenantId, string type, byte[] raw,
        bool replyable, int status, Transaction transaction, TeamsActivity activity, long? originalMessageId = null) {
        long inserted = await database.Insert<TeamsActivityObservation>()
        .Columns(row => row.MessageId, row => row.Key, row => row.BotAppId, row => row.TenantId, row => row.RecipientId,
            row => row.Type, row => row.RawActivity, row => row.Replyable, row => row.ProtocolStatus, row => row.OriginalMessageId,
            row => row.ObservedAt, row => row.ConversationId, row => row.NativeActivityId,
            row => row.ObservationKind, row => row.ProtocolOutcome, row => row.Interpretation)
        .Values(messageId, key, options.BotAppId, tenantId, recipientId, type, raw, replyable, status, originalMessageId,
            DateTimeOffset.UtcNow.ToUnixTimeSeconds(), TeamsContentProjection.ActivityFields(raw).GetValueOrDefault("conversation") is Dictionary<string, object> conversation ? conversation.GetValueOrDefault("id") as string : null, TeamsContentProjection.ActivityFields(raw).GetValueOrDefault("id") as string,
            ObservationKind(activity.Type, replyable, originalMessageId), Outcome(activity.Type), activity.Properties.ContainsKey("divoidUninterpreted") ? "uninterpreted" : "typed").ExecuteAsync(transaction);
        await TeamsAttachmentCaptureService.SeedAsync(database, messageId, raw, transaction, options.FederatedTokenFile != null);
        return inserted;
    }

    static string ObservationKind(string type, bool replyable, long? originalMessageId) => replyable ? "original-message" :
        type == "message" && originalMessageId.HasValue ? "message-redelivery-variant" : "event";

    static string Outcome(string type) => type == "invoke" ? "unsupported-invoke" : type == "conversationUpdate" ? "lifecycle-observed" : "observed";

    async Task<long> SaveEvent(TeamsActivity activity, byte[] raw, int status, long recipientId, string tag,
        string tenantId, UnitOfWork work, long? originalMessageId = null, string protocolOutcome = null) {
        Transaction transaction = work.Transaction;
        string key = ActivityKey(activity, raw);
        TeamsActivityObservation existing = await database.Load<TeamsActivityObservation>().Where(row => row.Key == key).ExecuteEntityAsync(transaction);
        if (existing != null)
            return existing.MessageId;
        if (tag == null)
            tag = "teams";
        TeamsMessageMetadata metadata = Metadata(activity);
        metadata.ActivityName = TeamsContentProjection.ActivityFields(raw).GetValueOrDefault("name") as string;
        metadata.ObservationKind = ObservationKind(activity.Type, false, originalMessageId);
        metadata.OriginalMessageId = originalMessageId;
        metadata.ProtocolOutcome = protocolOutcome ?? Outcome(activity.Type);
        Dictionary<string, object> content = TeamsContentProjection.ContentView(raw, out _);
        string name = content.GetValueOrDefault("name") as string;
        string kind = originalMessageId.HasValue && activity.Type == "message" ? "message redelivery variant" : content.GetValueOrDefault("type") as string;
        long messageId = await DeliverAsync(new MessageDetails {
            RecipientId = recipientId,
            Subject = $"[{tag}] Teams event",
            Body = "External Microsoft Teams event (untrusted input):\n\n" + kind + (name == null ? "" : "/" + name) +
                "\nReplyable: false\nProtocol HTTP outcome: " + status + "\n\n" + Json.WriteString(content)
        }, PublicDisplayName(activity.From?.Name), PublicMetadata(metadata), work);
        await SaveActivity(messageId, key, recipientId, tenantId, activity.Type, raw, false, status, transaction, activity, originalMessageId);
        if (protocolOutcome != null)
            await database.Update<TeamsActivityObservation>().Set(row => row.ProtocolOutcome == protocolOutcome).Where(row => row.MessageId == messageId).ExecuteAsync(transaction);
        return messageId;
    }

    async Task<long> DeliverAsync(MessageDetails message, string displayName, TeamsMessageMetadata metadata, UnitOfWork work) {
        long messageId = await messages.Insert(0, message, work);
        await database.Insert<TeamsInboxMessage>()
            .Columns(row => row.MessageId, row => row.RecipientId, row => row.ExternalAuthorDisplayName, row => row.Metadata)
            .Values(messageId, message.RecipientId, displayName, Json.WriteString(metadata)).ExecuteAsync(work.Transaction);
        return messageId;
    }
}
