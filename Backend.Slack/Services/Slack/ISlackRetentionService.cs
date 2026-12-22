namespace Backend.Services.Slack;

/// <summary>Ends the retention of Slack records whose inbox message is gone.</summary>
public interface ISlackRetentionService {
    /// <summary>Removes expired records.</summary>
    /// <returns>The asynchronous cleanup.</returns>
    Task CleanupAsync();

    /// <summary>Starts the expiry of one bounded batch of records whose inbox message was deleted.</summary>
    /// <param name="after">The last message identifier of the previous batch, zero to start over.</param>
    /// <returns>The cursor of the next batch, zero after the last record.</returns>
    Task<long> ReconcileDeletedMessagesAsync(long after);
}
