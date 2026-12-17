using Backend.Models.Messages;
using Backend.Services.Messages;
using Pooshit.AspNetCore.Services.Errors.Exceptions;
using Pooshit.Ocelot.Clients;

namespace Backend.Services.Teams;

/// <summary>Reads recipient-private completed attachments and removes expired child attempts.</summary>
public sealed partial class TeamsMessageService {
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

    /// <summary>Opens complete bytes only after the same original-recipient content authorization.</summary>
    /// <param name="callerId">The authenticated original recipient.</param>
    /// <param name="messageId">The parent observation.</param>
    /// <param name="index">The original native index.</param>
    /// <returns>A bounded streaming reader; never a source capability.</returns>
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

    /// <summary>Removes one bounded batch of logically expired private observations and every child attempt.</summary>
    /// <returns>The cleanup operation.</returns>
    internal async Task CleanupAttachmentsAsync() {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        List<long> ids = new();
        await foreach (TeamsActivityObservation parent in database.Load<TeamsActivityObservation>()
            .Where(row => row.ExpiresAt != null && row.ExpiresAt <= now).Limit(64).ExecuteEntitiesAsync()) ids.Add(parent.MessageId);
        foreach (long id in ids)
            await MessageService.Transact(database, async transaction => {
                long removed = await database.Delete<TeamsActivityObservation>().Where(row => row.MessageId == id && row.ExpiresAt <= now).ExecuteAsync(transaction);
                if (removed == 1) {
                    await database.Delete<TeamsAttachmentChunk>().Where(row => row.MessageId == id).ExecuteAsync(transaction);
                    await database.Delete<TeamsAttachmentCapture>().Where(row => row.MessageId == id).ExecuteAsync(transaction);
                }
                return true;
            });
    }
}
