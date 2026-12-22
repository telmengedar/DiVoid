using Backend.Models.Messages;
using Backend.Services.Users;
using Pooshit.AspNetCore.Services.Errors.Exceptions;
using Pooshit.Ocelot.Entities;

namespace Backend.Services.Teams;

/// <inheritdoc />
public sealed class TeamsActivityService : ITeamsActivityService {
    readonly IEntityManager database;
    readonly TeamsRoutingOptions options;
    readonly IUserService users;
    readonly ITeamsReplyService replies;
    readonly ITeamsRetentionService retention;

    /// <summary>Creates the retained-activity reads.</summary>
    /// <param name="database">The application database.</param>
    /// <param name="options">The trusted bot configuration.</param>
    /// <param name="users">The core user checks.</param>
    /// <param name="replies">The reply-origin authorization.</param>
    /// <param name="retention">The retention cleanup.</param>
    public TeamsActivityService(IEntityManager database, TeamsRoutingOptions options, IUserService users, ITeamsReplyService replies, ITeamsRetentionService retention) {
        this.database = database;
        this.options = options;
        this.users = users;
        this.replies = replies;
        this.retention = retention;
    }

    /// <inheritdoc />
    public async Task<TeamsActivityDetails> GetActivityAsync(long callerId, long messageId) {
        TeamsActivityObservation row = await AuthorizedObservation(callerId, messageId, cleanup: true);
        if (row == null) {
            await replies.AuthorizedOrigin(callerId, messageId);
            return new TeamsActivityDetails { MessageId = messageId, Availability = "not-captured", Replyable = true, Attachments = [] };
        }
        Dictionary<string, object> content = TeamsContentProjection.ContentView(row.RawActivity, out TeamsContentOmission[] omissions);
        Dictionary<string, object> original = TeamsContentProjection.ActivityFields(row.RawActivity);
        TeamsAttachmentMetadata[] items = AttachmentIndex(content);
        if (original.GetValueOrDefault("attachments") is IEnumerable<object> descriptors) {
            int index = 0;
            foreach (object descriptor in descriptors)
                items[index++].CaptureDiagnostics = CaptureDiagnostics(original, descriptor, row.AttachmentCapturesSeeded);
        }
        return new TeamsActivityDetails {
            MessageId = messageId,
            Availability = "captured",
            ActivityType = content.GetValueOrDefault("type") as string,
            Replyable = row.Replyable,
            OriginalMessageId = row.OriginalMessageId,
            ObservedAt = row.ObservedAt,
            ExpiresAt = row.ExpiresAt,
            RawRetained = true,
            Interpretation = row.Interpretation,
            NativeActivityId = content.GetValueOrDefault("id") as string,
            ConversationId = (content.GetValueOrDefault("conversation") as Dictionary<string, object>)?.GetValueOrDefault("id") as string,
            ActivityName = content.GetValueOrDefault("name") as string,
            ReplyToId = content.GetValueOrDefault("replyToId") as string,
            Timestamp = content.GetValueOrDefault("timestamp") as string,
            ObservationKind = row.ObservationKind,
            Protocol = new TeamsActivityProtocol { Status = row.ProtocolStatus, Outcome = row.ProtocolOutcome },
            Activity = content,
            Omissions = omissions,
            ReadableText = TeamsContentProjection.ReadableContent(content),
            Attachments = await AttachmentAvailability(messageId, items)
        };
    }

    /// <inheritdoc />
    public async Task<TeamsAttachmentMetadata> GetAttachmentAsync(long callerId, long messageId, int index) {
        TeamsActivityDetails activity = await GetActivityAsync(callerId, messageId);
        if (index < 0 || index >= activity.Attachments.Length)
            throw new NotFoundException<Message>(messageId);
        return activity.Attachments[index];
    }

    /// <inheritdoc />
    public async Task<Stream> OpenAttachmentAsync(long callerId, long messageId, int index) {
        TeamsAttachmentMetadata metadata = await GetAttachmentAsync(callerId, messageId, index);
        if (metadata.Availability != "captured") throw new NotFoundException<Message>(messageId);
        TeamsAttachmentCapture capture = await database.Load<TeamsAttachmentCapture>()
            .Where(item => item.MessageId == messageId && item.NativeIndex == index && item.State == "captured").ExecuteEntityAsync();
        if (capture == null) throw new NotFoundException<Message>(messageId);
        return new TeamsAttachmentReadStream(database, capture, async () => {
            if (await AuthorizedObservation(callerId, messageId) == null) throw new NotFoundException<Message>(messageId);
        });
    }

    async Task<TeamsActivityObservation> AuthorizedObservation(long callerId, long messageId, bool cleanup = false) {
        if (!options.Enabled || callerId <= 0)
            throw new NotFoundException<Message>(messageId);
        TeamsActivityObservation row = await database.Load<TeamsActivityObservation>().Where(activity => activity.MessageId == messageId && activity.RecipientId == callerId).ExecuteEntityAsync();
        if (cleanup) await retention.CleanupAsync();
        if (row == null) return null;
        if (row.BotAppId != options.BotAppId || !Guid.TryParse(row.TenantId, out Guid tenant) || tenant == Guid.Empty ||
            (options.AllowedTenantIds.Count > 0 && !options.AllowedTenantIds.Contains(tenant)) ||
            row.ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() ||
            !await users.IsEnabled(callerId))
            throw new NotFoundException<Message>(messageId);
        if (row.Replyable)
            await replies.AuthorizedOrigin(callerId, messageId);
        return row;
    }

    async Task<TeamsAttachmentMetadata[]> AttachmentAvailability(long messageId, TeamsAttachmentMetadata[] items) {
        await foreach (TeamsAttachmentCapture row in database.Load<TeamsAttachmentCapture>().Where(item => item.MessageId == messageId).ExecuteEntitiesAsync()) {
            if (row.NativeIndex < 0 || row.NativeIndex >= items.Length) continue;
            TeamsAttachmentMetadata item = items[row.NativeIndex];
            item.Availability = row.State;
            item.Reason = row.Reason;
            item.DownloadName = TeamsPublicText.PublicText(row.DownloadName, "/attachment/name", new List<TeamsContentOmission>());
            item.DownloadContentType = row.ContentType;
            item.Size = row.Size;
            item.Sha256 = row.Sha256;
            item.SourceStatus = row.SourceStatus;
            item.CaptureDiagnostics.CaptureRowPresent = true;
            item.CaptureDiagnostics.FetchClass = row.FetchClass switch { null => null, "embedded" or "inline" or "personal" => row.FetchClass, _ => "unknown" };
            item.CaptureDiagnostics.Attempts = row.Attempts;
        }
        return items;
    }

    static TeamsAttachmentMetadata[] AttachmentIndex(Dictionary<string, object> content) =>
        content.GetValueOrDefault("attachments") is IEnumerable<object> attachments ? attachments.Select((value, index) => {
            Dictionary<string, object> fields = value as Dictionary<string, object>;
            return new TeamsAttachmentMetadata {
                Index = index,
                Availability = "not-captured",
                Name = fields?.GetValueOrDefault("name") as string,
                ContentType = fields?.GetValueOrDefault("contentType") as string
            };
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
}
