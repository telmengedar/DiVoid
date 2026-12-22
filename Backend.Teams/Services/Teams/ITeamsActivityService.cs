using Backend.Models.Messages;

namespace Backend.Services.Teams;

/// <summary>Serves the retained activity content and attachment bytes to their original recipient.</summary>
public interface ITeamsActivityService {
    /// <summary>Reads untrusted retained content for its original recipient.</summary>
    /// <param name="callerId">The authenticated reader.</param>
    /// <param name="messageId">The owning inbox observation identifier.</param>
    /// <returns>The safe content envelope, never the private raw bytes.</returns>
    Task<TeamsActivityDetails> GetActivityAsync(long callerId, long messageId);

    /// <summary>Reads one native-position attachment descriptor without fetching bytes.</summary>
    /// <param name="callerId">The authenticated original recipient.</param>
    /// <param name="messageId">The owning inbox observation identifier.</param>
    /// <param name="index">The original zero-based native attachment position.</param>
    /// <returns>The supplied descriptor and explicit byte availability.</returns>
    Task<TeamsAttachmentMetadata> GetAttachmentAsync(long callerId, long messageId, int index);

    /// <summary>Opens complete bytes only after the same original-recipient content authorization.</summary>
    /// <param name="callerId">The authenticated original recipient.</param>
    /// <param name="messageId">The parent observation.</param>
    /// <param name="index">The original native index.</param>
    /// <returns>A bounded streaming reader; never a source capability.</returns>
    Task<Stream> OpenAttachmentAsync(long callerId, long messageId, int index);
}
