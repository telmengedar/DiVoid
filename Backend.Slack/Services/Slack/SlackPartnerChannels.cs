using Backend.Services.Settings;
using Backend.Services.Users;
using Pooshit.Ocelot.Clients;

namespace Backend.Services.Slack;

/// <inheritdoc />
public sealed class SlackPartnerChannels : ISlackPartnerChannels {
    readonly ISettingStore settings;
    readonly SlackPartnerChannelSetting setting;
    readonly IUserService users;

    /// <summary>Creates the partner list reader.</summary>
    /// <param name="settings">The stored settings.</param>
    /// <param name="setting">The setting naming the open channels.</param>
    /// <param name="users">The core permission check.</param>
    public SlackPartnerChannels(ISettingStore settings, SlackPartnerChannelSetting setting, IUserService users) {
        this.settings = settings;
        this.setting = setting;
        this.users = users;
    }

    /// <inheritdoc />
    public async Task<bool> IsListedAsync(string channel) =>
        (await settings.Read(setting))?.Contains(channel) == true;

    /// <inheritdoc />
    public Task<bool> MayBeChangedByAsync(long recipientId, Transaction transaction) =>
        users.HoldsAdminPermission(recipientId, transaction);
}
