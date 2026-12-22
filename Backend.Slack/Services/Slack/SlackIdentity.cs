using Backend.Models.Slack;
using Pooshit.Http;
using Pooshit.Http.Paths;

namespace Backend.Services.Slack;

/// <inheritdoc />
public sealed class SlackIdentity(ISlackWebApi api) : ISlackIdentity {
    SlackIdentityResponse known;

    /// <inheritdoc />
    public async Task<SlackIdentityResponse> GetAsync(CancellationToken budget) {
        if (known != null)
            return known;
        SlackIdentityResponse answer = await api.GetAsync<SlackIdentityResponse>("auth.test", new QueryParameters(), budget);
        if (answer is not { Ok: true } || string.IsNullOrEmpty(answer.TeamId) || string.IsNullOrEmpty(answer.UserId))
            return null;
        return known = answer;
    }
}
