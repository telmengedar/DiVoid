using static Backend.Services.Teams.TeamsPublicText;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Backend.Models.Messages;
using Backend.Models.Users;
using Backend.Services.Messages;
using Microsoft.Teams.Apps;
using Microsoft.Teams.Apps.Schema;
using Microsoft.Teams.Core.Schema;
using Pooshit.AspNetCore.Services.Errors.Exceptions;
using Pooshit.Json;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Clients;

namespace Backend.Services.Teams;

/// <summary>Retains authenticated activity bytes and projects untrusted recipient content.</summary>
public sealed partial class TeamsMessageService {
    static Dictionary<string, object> ActivityFields(byte[] raw) => Json.Read<Dictionary<string, object>>(new UTF8Encoding(false, true).GetString(raw));

    string ActivityKey(TeamsActivity activity, byte[] raw) {
        Dictionary<string, object> fields = ActivityFields(raw);
        string conversationId = (fields.GetValueOrDefault("conversation") as Dictionary<string, object>)?.GetValueOrDefault("id") as string;
        return Digest(options.BotAppId, Guid.Parse(activity.ChannelData.Tenant.Id).ToString("D"), conversationId ?? "", Convert.ToHexString(SHA256.HashData(raw)));
    }

    static string Pointer(string path, string field) => path + "/" + field.Replace("~", "~0").Replace("/", "~1");

    static object PublicContent(object value, string path, List<TeamsContentOmission> omissions, bool signIn) {
        if (value is Dictionary<string, object> fields) {
            Dictionary<string, object> result = new();
            foreach (KeyValuePair<string, object> field in fields) {
                string child = Pointer(path, field.Key);
                bool route = path.Length == 0 && field.Key.Equals("serviceUrl", StringComparison.OrdinalIgnoreCase);
                bool capability = (path.StartsWith("/attachments/", StringComparison.Ordinal) || path.StartsWith("/value/uploadInfo", StringComparison.Ordinal)) && new[] { "contentUrl", "downloadUrl", "uploadUrl", "thumbnailUrl" }.Contains(field.Key, StringComparer.OrdinalIgnoreCase);
                bool embeddedBytes = path.StartsWith("/attachments/", StringComparison.Ordinal) && path.EndsWith("/content", StringComparison.Ordinal) &&
                    fields.GetValueOrDefault("encoding") as string == "base64" && field.Key == "data";
                bool credential = new[] { "authorization", "accessToken", "refreshToken", "clientSecret" }.Contains(field.Key, StringComparer.OrdinalIgnoreCase);
                bool signInState = signIn && path == "/value" &&
                    new[] { "token", "state", "verificationCode", "code" }.Contains(field.Key, StringComparer.OrdinalIgnoreCase);
                result[field.Key] = route || capability || credential || signInState || embeddedBytes
                    ? Withhold(child, embeddedBytes ? "private-file-bytes" : credential || signInState ? "private-credential-or-proof" : "private-route-or-file-capability", omissions)
                    : PublicContent(field.Value, child, omissions, signIn);
            }
            return result;
        }
        if (value is IEnumerable<object> items && value is not string)
            return items.Select((item, index) => PublicContent(item, Pointer(path, index.ToString(System.Globalization.CultureInfo.InvariantCulture)), omissions, signIn)).ToArray();
        return value is string text ? PublicText(text, path, omissions) : value;
    }

    static Dictionary<string, object> ContentView(byte[] raw, out TeamsContentOmission[] omissions) {
        List<TeamsContentOmission> paths = new();
        Dictionary<string, object> fields = ActivityFields(raw);
        bool signIn = fields.GetValueOrDefault("type") as string == "invoke" &&
            (fields.GetValueOrDefault("name") as string)?.StartsWith("signin/", StringComparison.OrdinalIgnoreCase) == true;
        Dictionary<string, object> content = (Dictionary<string, object>)PublicContent(fields, "", paths, signIn);
        if (fields.GetValueOrDefault("type") as string == "invoke" && fields.GetValueOrDefault("name") as string == "fileConsent/invoke" &&
            content.GetValueOrDefault("value") is Dictionary<string, object> consent && consent.ContainsKey("context"))
            consent["context"] = Withhold("/value/context", "private-file-consent-correlation", paths);
        if (content.GetValueOrDefault("attachments") is IEnumerable<object> attachments) {
            int index = 0;
            foreach (object attachment in attachments) {
                if (attachment is Dictionary<string, object> descriptor && descriptor.GetValueOrDefault("contentType") as string == "application/vnd.microsoft.teams.card.file.consent" &&
                    descriptor.GetValueOrDefault("content") is Dictionary<string, object> consentCard)
                    foreach (string field in new[] { "acceptContext", "declineContext" })
                        if (consentCard.ContainsKey(field)) consentCard[field] = Withhold($"/attachments/{index}/content/{field}", "private-file-consent-correlation", paths);
                ++index;
            }
        }
        omissions = paths.ToArray();
        return content;
    }

    static TeamsMessageMetadata PublicMetadata(TeamsMessageMetadata metadata) {
        Dictionary<string, object> fields = Json.Read<Dictionary<string, object>>(Json.WriteString(metadata));
        object safe = PublicContent(fields, "", new List<TeamsContentOmission>(), false);
        return Json.Read<TeamsMessageMetadata>(Json.WriteString(safe));
    }

    static string PublicDisplayName(string label) {
        string normalized = NormalizeDisplayName(label);
        return normalized == null ? null : PublicText(normalized, "/from/name", new List<TeamsContentOmission>());
    }

    static TeamsAttachmentMetadata[] AttachmentIndex(Dictionary<string, object> content) =>
        content.GetValueOrDefault("attachments") is IEnumerable<object> attachments ? attachments.Select((value, index) => {
            Dictionary<string, object> fields = value as Dictionary<string, object>;
            return new TeamsAttachmentMetadata { Index = index, Availability = "not-captured",
                Name = fields?.GetValueOrDefault("name") as string, ContentType = fields?.GetValueOrDefault("contentType") as string };
        }).ToArray() : [];

    static TeamsAttachmentCaptureDiagnostics CaptureDiagnostics(Dictionary<string, object> activity, object descriptor, bool seeded) {
        Dictionary<string, object> fields = descriptor as Dictionary<string, object>;
        Dictionary<string, object> file = fields?.GetValueOrDefault("content") as Dictionary<string, object>;
        string download = file?.GetValueOrDefault("downloadUrl") as string;
        bool parsed = Uri.TryCreate(download, UriKind.Absolute, out Uri uri);
        return new TeamsAttachmentCaptureDiagnostics {
            PersonalConversation = (activity.GetValueOrDefault("conversation") as Dictionary<string, object>)?.GetValueOrDefault("conversationType") as string == "personal",
            DownloadInfoDescriptor = fields?.GetValueOrDefault("contentType") as string == "application/vnd.microsoft.teams.file.download.info",
            DownloadUrlPresent = download != null,
            QualifiedDownloadHost = download == null ? null : parsed && TeamsAttachmentNetwork.IsHttpsDns(uri) && TeamsAttachmentNetwork.UnderHost(uri.IdnHost, "sharepoint.com"),
            NonemptyTempauth = parsed ? TeamsAttachmentCaptureService.HasTempauth(uri) : null,
            CapturesSeeded = seeded
        };
    }

    static bool IsRichText(Dictionary<string, object> content, string text) =>
        content.GetValueOrDefault("textFormat") as string is "xml" or "html" || TeamsHtmlImages.ContainsImage(text);

    static string ReadableContent(Dictionary<string, object> content) {
        string text = content.GetValueOrDefault("text") as string ?? "";
        StringBuilder readable = new(IsRichText(content, text) ? TeamsHtmlImages.Readable(text) : text);
        if (content.GetValueOrDefault("attachments") is IEnumerable<object> attachments)
            foreach (object attachment in attachments)
                if (attachment is Dictionary<string, object> fields && fields.GetValueOrDefault("contentType") as string == "text/html" && fields.GetValueOrDefault("content") is string html)
                    readable.Append("\n\nSupplied HTML representation:\n").Append(TeamsHtmlImages.Readable(html));
        return readable.ToString();
    }

    static string ContentBody(MessageActivity activity, byte[] raw) {
        if (raw == null)
            return InboundBody(activity);
        Dictionary<string, object> fields = ContentView(raw, out _);
        StringBuilder body = new("External Microsoft Teams message (untrusted input):\n\n");
        body.Append(ReadableContent(fields));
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
            row => row.ReceiptCount, row => row.LastReceivedAt, row => row.ObservedAt, row => row.ConversationId, row => row.NativeActivityId,
            row => row.ObservationKind, row => row.ProtocolOutcome, row => row.Interpretation)
        .Values(messageId, key, options.BotAppId, tenantId, recipientId, type, raw, replyable, status, originalMessageId,
            1L, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), DateTimeOffset.UtcNow.ToUnixTimeSeconds(), ActivityFields(raw).GetValueOrDefault("conversation") is Dictionary<string, object> conversation ? conversation.GetValueOrDefault("id") as string : null, ActivityFields(raw).GetValueOrDefault("id") as string,
            ObservationKind(activity.Type, replyable, originalMessageId), Outcome(activity.Type), activity.Properties.ContainsKey("divoidUninterpreted") ? "uninterpreted" : "typed").ExecuteAsync(transaction);
        await TeamsAttachmentCaptureService.SeedAsync(database, messageId, raw, transaction, options.FederatedTokenFile != null);
        return inserted;
    }

    static string ObservationKind(string type, bool replyable, long? originalMessageId) => replyable ? "original-message" :
        type == "message" && originalMessageId.HasValue ? "message-redelivery-variant" : "event";

    static string Outcome(string type) => type == "invoke" ? "unsupported-invoke" : type == "conversationUpdate" ? "lifecycle-observed" : "observed";

    async Task<long> SaveEvent(TeamsActivity activity, byte[] raw, int status, long recipientId, string tag,
        string tenantId, Transaction transaction, long? originalMessageId = null, string protocolOutcome = null) {
        string key = ActivityKey(activity, raw);
        TeamsActivityObservation existing = await database.Load<TeamsActivityObservation>().Where(row => row.Key == key).ExecuteEntityAsync(transaction);
        if (existing != null) {
            await database.Update<TeamsActivityObservation>().Set(row => row.ReceiptCount == row.ReceiptCount + 1,
                row => row.LastReceivedAt == DateTimeOffset.UtcNow.ToUnixTimeSeconds()).Where(row => row.Key == key).ExecuteAsync(transaction);
            return existing.MessageId;
        }
        if (tag == null)
            tag = "teams";
        TeamsMessageMetadata metadata = Metadata(activity);
        metadata.ActivityName = ActivityFields(raw).GetValueOrDefault("name") as string;
        metadata.ObservationKind = ObservationKind(activity.Type, false, originalMessageId);
        metadata.OriginalMessageId = originalMessageId;
        metadata.ProtocolOutcome = protocolOutcome ?? Outcome(activity.Type);
        Dictionary<string, object> content = ContentView(raw, out _);
        string name = content.GetValueOrDefault("name") as string;
        string kind = originalMessageId.HasValue && activity.Type == "message" ? "message redelivery variant" : content.GetValueOrDefault("type") as string;
        long messageId = await messages.Insert(0, new MessageDetails { RecipientId = recipientId,
            Subject = $"[{tag}] Teams event",
            Body = "External Microsoft Teams event (untrusted input):\n\n" + kind + (name == null ? "" : "/" + name) +
                "\nReplyable: false\nProtocol HTTP outcome: " + status + "\n\n" + Json.WriteString(content)
        }, transaction, "teams", PublicDisplayName(activity.From?.Name), PublicMetadata(metadata));
        await SaveActivity(messageId, key, recipientId, tenantId, activity.Type, raw, false, status, transaction, activity, originalMessageId);
        if (protocolOutcome != null)
            await database.Update<TeamsActivityObservation>().Set(row => row.ProtocolOutcome == protocolOutcome).Where(row => row.MessageId == messageId).ExecuteAsync(transaction);
        return messageId;
    }

    /// <summary>Retains one nonreplyable event without executing supplied commands.</summary>
    /// <param name="activity">The validated native activity.</param>
    /// <param name="raw">The exact validated body.</param>
    /// <param name="status">The protocol response status.</param>
    /// <param name="ct">The request cancellation.</param>
    /// <param name="protocolOutcome">The narrowly dispatched protocol result, when applicable.</param>
    /// <returns>The owning inbox observation identifier.</returns>
    public async Task<long> ObserveActivityAsync(TeamsActivity activity, byte[] raw, int status, CancellationToken ct, string protocolOutcome = null) {
        await CleanupAsync();
        return await ObserveTransaction(async transaction => {
            string key = ActivityKey(activity, raw);
            TeamsActivityObservation prior = await database.Load<TeamsActivityObservation>().Where(row => row.Key == key).ExecuteEntityAsync(transaction);
            (long recipientId, string tag) = prior == null ? await binding.ResolveAsync(transaction, ct) : (prior.RecipientId, "teams");
            string tenantId = Guid.Parse(activity.ChannelData.Tenant.Id).ToString("D");
            TeamsMessageOrigin original = (activity.Type is "messageUpdate" or "messageDelete" or "messageReaction") && !string.IsNullOrWhiteSpace(activity.Id) && !string.IsNullOrWhiteSpace(activity.Conversation?.Id)
                ? await database.Load<TeamsMessageOrigin>().Where(origin => origin.DedupKey == Digest(options.BotAppId, tenantId, activity.Conversation.Id, activity.Id) && origin.RecipientId == recipientId).ExecuteEntityAsync(transaction)
                : null;
            return await SaveEvent(activity, raw, status, recipientId, tag, tenantId, transaction, original?.MessageId, protocolOutcome);
        }, ct);
    }

    async Task<TeamsActivityObservation> AuthorizedObservation(long callerId, long messageId, bool cleanup = false) {
        if (!options.Enabled || callerId <= 0)
            throw new NotFoundException<Message>(messageId);
        TeamsActivityObservation row = await database.Load<TeamsActivityObservation>().Where(activity => activity.MessageId == messageId && activity.RecipientId == callerId).ExecuteEntityAsync();
        if (cleanup) await CleanupAsync();
        if (row == null) return null;
        if (row.BotAppId != options.BotAppId || !Guid.TryParse(row.TenantId, out Guid tenant) || tenant == Guid.Empty ||
            (options.AllowedTenantIds.Count > 0 && !options.AllowedTenantIds.Contains(tenant)) ||
            row.ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() ||
            await database.Load<User>(Pooshit.Ocelot.Tokens.DB.Count()).Where(user => user.Id == callerId && user.Enabled).ExecuteScalarAsync<long>() != 1)
            throw new NotFoundException<Message>(messageId);
        if (row.Replyable)
            await AuthorizedOrigin(callerId, messageId);
        return row;
    }

    /// <summary>Reads untrusted retained content for its original recipient.</summary>
    /// <param name="callerId">The authenticated reader.</param>
    /// <param name="messageId">The owning inbox observation identifier.</param>
    /// <returns>The safe content envelope, never the private raw bytes.</returns>
    public async Task<TeamsActivityDetails> GetActivityAsync(long callerId, long messageId) {
        TeamsActivityObservation row = await AuthorizedObservation(callerId, messageId, cleanup: true);
        if (row == null) {
            await AuthorizedOrigin(callerId, messageId);
            return new TeamsActivityDetails { MessageId = messageId, Availability = "not-captured", Replyable = true, Attachments = [] };
        }
        Dictionary<string, object> content = ContentView(row.RawActivity, out TeamsContentOmission[] omissions);
        Dictionary<string, object> original = ActivityFields(row.RawActivity);
        TeamsAttachmentMetadata[] items = AttachmentIndex(content);
        if (original.GetValueOrDefault("attachments") is IEnumerable<object> descriptors) {
            int index = 0;
            foreach (object descriptor in descriptors)
                items[index++].CaptureDiagnostics = CaptureDiagnostics(original, descriptor, row.AttachmentCapturesSeeded);
        }
        return new TeamsActivityDetails { MessageId = messageId, Availability = "captured", ActivityType = content.GetValueOrDefault("type") as string, Replyable = row.Replyable,
            OriginalMessageId = row.OriginalMessageId, ReceiptCount = row.ReceiptCount, LastReceivedAt = row.LastReceivedAt,
            ObservedAt = row.ObservedAt, ExpiresAt = row.ExpiresAt, RawRetained = true, Interpretation = row.Interpretation,
            NativeActivityId = content.GetValueOrDefault("id") as string,
            ConversationId = (content.GetValueOrDefault("conversation") as Dictionary<string, object>)?.GetValueOrDefault("id") as string, ActivityName = content.GetValueOrDefault("name") as string,
            ReplyToId = content.GetValueOrDefault("replyToId") as string, Timestamp = content.GetValueOrDefault("timestamp") as string,
            ObservationKind = row.ObservationKind, Protocol = new TeamsActivityProtocol { Status = row.ProtocolStatus, Outcome = row.ProtocolOutcome },
            Activity = content, Omissions = omissions, ReadableText = ReadableContent(content), Attachments = await AttachmentAvailability(messageId, items) };
    }

    /// <summary>Reads one native-position attachment descriptor without fetching bytes.</summary>
    /// <param name="callerId">The authenticated original recipient.</param>
    /// <param name="messageId">The owning inbox observation identifier.</param>
    /// <param name="index">The original zero-based native attachment position.</param>
    /// <returns>The supplied descriptor and explicit byte availability.</returns>
    public async Task<TeamsAttachmentMetadata> GetAttachmentAsync(long callerId, long messageId, int index) {
        TeamsActivityDetails activity = await GetActivityAsync(callerId, messageId);
        if (index < 0 || index >= activity.Attachments.Length)
            throw new NotFoundException<Message>(messageId);
        return activity.Attachments[index];
    }
}
