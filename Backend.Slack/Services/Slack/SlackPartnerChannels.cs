using Backend.Services.OperatorLists;
using Backend.Services.Users;
using Pooshit.Ocelot.Clients;

namespace Backend.Services.Slack;

/// <inheritdoc />
public sealed class SlackPartnerChannels : ISlackPartnerChannels {
    readonly IOperatorListReader lists;
    readonly IUserService users;

    /// <summary>Creates the partner list reader.</summary>
    /// <param name="lists">The trusted operator lists.</param>
    /// <param name="users">The core permission check.</param>
    public SlackPartnerChannels(IOperatorListReader lists, IUserService users) {
        this.lists = lists;
        this.users = users;
    }

    /// <inheritdoc />
    public async Task<bool> IsListedAsync(string channel) =>
        (await lists.ReadAsync("slack-partner-channels")).Lines.Contains(channel);

    /// <inheritdoc />
    public Task<bool> MayBeChangedByAsync(long recipientId, Transaction transaction) =>
        users.HoldsAdminPermission(recipientId, transaction);
}
