using Backend.Models.Slack;

namespace Backend.Services.Slack;

/// <summary>Who the bot token belongs to.</summary>
public interface ISlackIdentity {
    /// <summary>Asks Slack for the bot's own identity once and keeps it.</summary>
    /// <param name="budget">The time all lookups of one request share.</param>
    /// <returns>The own workspace and bot user, or <c>null</c> while Slack has not told them.</returns>
    Task<SlackIdentityResponse> GetAsync(CancellationToken budget);
}
