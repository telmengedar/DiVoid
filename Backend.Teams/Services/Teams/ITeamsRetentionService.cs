namespace Backend.Services.Teams;

/// <summary>Expires and removes retained Teams records.</summary>
public interface ITeamsRetentionService {
    /// <summary>Removes one bounded batch of expired observations and reply origins.</summary>
    /// <returns>The cleanup operation.</returns>
    Task CleanupAsync();

    /// <summary>Removes one bounded batch of logically expired private observations and every child attempt.</summary>
    /// <returns>The cleanup operation.</returns>
    Task CleanupAttachmentsAsync();

    /// <summary>Starts the retention window of the Teams records among the next 64 candidates whose inbox message was deleted.</summary>
    /// <param name="after">The highest message identifier the previous step reconciled, or 0 to begin a sweep.</param>
    /// <returns>The cursor for the next step, or 0 when no candidate lies above <paramref name="after" />.</returns>
    Task<long> ReconcileDeletedMessagesAsync(long after);
}
