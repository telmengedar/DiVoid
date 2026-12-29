using Backend.Services.Settings;
using Backend.Services.Slack;
using Backend.tests.Fixtures;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>The values the Slack settings accept.</summary>
[TestFixture, Parallelizable]
public sealed class SlackSettingTests {
    [TestCase("\"C0OPEN\""), Parallelizable, Category("Unit")]
    [TestCase("null")]
    [TestCase("[1]")]
    [TestCase("[\"\"]")]
    [TestCase("[\"C0 OPEN\"]")]
    [TestCase("[\"C0\\u200bOPEN\"]")]
    [TestCase("[\"C0OPEN\",\"C0OPEN\"]")]
    public void Format_UnusableChannels_IsRefused(string value) {
        Assert.ThrowsAsync<ArgumentException>(() => new SlackPartnerChannelSetting().Format(Json.Read(value)));
    }

    [TestCase("[]"), Parallelizable, Category("Unit")]
    [TestCase("[\"C0OPEN\",\"G0OTHER\"]")]
    public async Task Format_Channels_StoresThem(string value) {
        string stored = await new SlackPartnerChannelSetting().Format(Json.Read(value));

        Assert.That(stored, Is.EqualTo(value));
    }

    [TestCase("1", "list of user ids"), Parallelizable]
    [TestCase("null", "list of user ids")]
    [TestCase("[\"1\"]", "list of user ids")]
    [TestCase("[0]", "list of user ids")]
    [TestCase("[-1]", "list of user ids")]
    [TestCase("[1.5]", "list of user ids")]
    [TestCase("[1,1]", "more than once")]
    [TestCase("[1,999999]", "no user with id 999999")]
    public async Task Format_UnusableSenders_IsRefused(string value, string reason) {
        using SlackDatabase database = await SlackDatabase.CreateAsync(false);
        Assert.That(await database.AddUserAsync(), Is.EqualTo(1));
        Setting setting = new SlackSenderSetting(database.Entities);

        ArgumentException? refused = Assert.ThrowsAsync<ArgumentException>(() => setting.Format(Json.Read(value)));

        Assert.That(refused!.Message, Does.Contain(reason));
    }

    [Test, Parallelizable]
    public async Task Format_ExistingUsers_StoresThemAlsoWhenDisabled([Values(false, true)] bool postgres) {
        using SlackDatabase database = await SlackDatabase.CreateAsync(postgres);
        long first = await database.AddUserAsync();
        long second = await database.AddUserAsync();
        await database.DisableUserAsync(second);
        Setting setting = new SlackSenderSetting(database.Entities);

        string stored = await setting.Format(new object[] { first, second });
        string empty = await setting.Format(Array.Empty<object>());

        Assert.That(stored, Is.EqualTo($"[{first},{second}]"));
        Assert.That(empty, Is.EqualTo("[]"));
        Assert.That(setting.Read(empty), Is.Empty);
    }
}
