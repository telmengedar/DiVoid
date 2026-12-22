using Backend.Models.Slack;

namespace Backend.Services.Slack;

/// <summary>The people and conversations a sender can reach, read live from Slack.</summary>
public interface ISlackDirectoryService {
    /// <summary>Lists the conversations the bot is in.</summary>
    /// <param name="callerId">The calling user.</param>
    /// <param name="count">The wanted page size.</param>
    /// <param name="cursor">The cursor of a previous page, absent for the first one.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>One page of conversations.</returns>
    Task<SlackTargetPage> ListTargetsAsync(long callerId, int? count, string cursor, CancellationToken cancellationToken);

    /// <summary>Lists the active people of the workspace.</summary>
    /// <param name="callerId">The calling user.</param>
    /// <param name="count">The wanted page size.</param>
    /// <param name="cursor">The cursor of a previous page, absent for the first one.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>One page of people.</returns>
    Task<SlackPersonPage> ListPeopleAsync(long callerId, int? count, string cursor, CancellationToken cancellationToken);
}
