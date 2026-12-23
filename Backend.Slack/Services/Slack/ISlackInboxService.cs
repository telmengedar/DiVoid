using Backend.Models.Slack;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.AspNetCore.Services.Formatters.DataStream;

namespace Backend.Services.Slack;

/// <summary>Recipient-scoped reads of delivered Slack messages.</summary>
public interface ISlackInboxService {
    /// <summary>Lists the Slack metadata of the caller's own inbox messages among the requested ids.</summary>
    /// <param name="callerId">The calling user.</param>
    /// <param name="messageIds">The requested inbox message identifiers, at most 500.</param>
    /// <param name="filter">Public fields, sort and paging controls.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The recipient-scoped page.</returns>
    Task<AsyncPageResponseWriter<SlackInboxMessageDetails>> ListAsync(long callerId, long[] messageIds, ListFilter filter, CancellationToken ct);

    /// <summary>Reads the retained content of one message of the caller.</summary>
    /// <param name="callerId">The calling user.</param>
    /// <param name="messageId">The inbox message identifier.</param>
    /// <returns>The content, marked untrusted.</returns>
    Task<SlackActivityDetails> GetActivityAsync(long callerId, long messageId);

    /// <summary>Fetches one attached file of an original recipient's message from Slack.</summary>
    /// <param name="callerId">The authenticated original recipient.</param>
    /// <param name="messageId">The inbox message identifier.</param>
    /// <param name="index">The zero-based position among the attachments.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The complete bytes, whose stream the caller closes.</returns>
    Task<SlackFileContent> OpenAttachmentAsync(long callerId, long messageId, int index, CancellationToken ct);
}
