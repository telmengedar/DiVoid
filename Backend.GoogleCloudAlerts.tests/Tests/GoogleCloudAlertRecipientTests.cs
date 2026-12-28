using System.Net;
using Backend.Models;
using Backend.Models.Messages;
using Backend.Models.Users;
using Backend.Modules;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Pooshit.Json;
using Pooshit.Ocelot.Entities;

namespace Backend.tests.Tests;

/// <summary>Who receives the alerts: the setting at work, and the copy from the configuration at start.</summary>
[TestFixture, Parallelizable]
public sealed class GoogleCloudAlertRecipientTests {
    static string Open(string id = "incident-1") => AlertFixture.Body(AlertFixture.Incident(id: id));

    static async Task<string> DatabaseWithOneUserAsync(string? stored = null) {
        string database = TestRunDirectory.DatabasePath("alerts-copy-" + Guid.NewGuid().ToString("N"));
        using IHost host = await StartAsync(database, new LogCapture(), null, null);
        IEntityManager entities = host.Services.GetRequiredService<IEntityManager>();
        await entities.Insert<User>()
            .Columns(user => user.Name, user => user.Enabled, user => user.Permissions, user => user.CreatedAt)
            .Values("recipient", true, "[]", DateTime.UtcNow).ExecuteAsync();
        if (stored != null)
            await entities.Insert<Metadata>().Columns(row => row.Name, row => row.Value).Values(AlertFixture.SettingName, stored).ExecuteAsync();
        await host.StopAsync();
        return database;
    }

    static async Task<IHost> StartAsync(string database, LogCapture logs, string? recipient, string? tag) {
        Dictionary<string, string?> configuration = AlertFixture.Configuration(database);
        configuration["GoogleCloudAlerts:RecipientId"] = recipient;
        configuration["GoogleCloudAlerts:Tag"] = tag;
        IHost host = TestSetup.CreateTestHost([new GoogleCloudAlertsModule()], services => services.AddSingleton<ILoggerProvider>(logs), configuration);
        await host.StartAsync();
        return host;
    }

    static async Task<string?> StoredAsync(IHost host) => (await host.Services.GetRequiredService<IEntityManager>()
        .Load<Metadata>().Where(row => row.Name == AlertFixture.SettingName).ExecuteEntityAsync())?.Value;

    static LogLevel[] CopyLogs(LogCapture logs) => logs.Entries
        .Where(entry => entry.Fields.TryGetValue("{OriginalFormat}", out object? format) && format is string text && text.StartsWith("event=alert.google-cloud.recipient."))
        .Select(entry => entry.Level).ToArray();

    [Test, Parallelizable]
    public async Task ReceiveAsync_RecipientChanged_NextAlertUsesIt() {
        using AlertFixture fixture = await AlertFixture.CreateAsync();
        string key = (await fixture.AddKeyAsync(fixture.RecipientId, "admin")).PlaintextKey;
        await fixture.PostAsync(Open());

        (HttpStatusCode put, _) = await fixture.SettingsAsync(HttpMethod.Put, AlertFixture.SettingName, key,
            Json.WriteString(new Dictionary<string, object> {
                ["value"] = new Dictionary<string, object> { ["userId"] = fixture.SenderId, ["tag"] = "ops" }
            }));
        await fixture.PostAsync(Open("incident-2"));

        Assert.That(put, Is.EqualTo(HttpStatusCode.OK));
        List<Message> messages = await fixture.MessagesAsync();
        Assert.That(messages.Select(message => message.RecipientId), Is.EqualTo(new[] { fixture.RecipientId, fixture.SenderId }));
        Assert.That(messages.Select(message => message.Subject.Split(' ')[0]), Is.EqualTo(new[] { "[teams]", "[ops]" }));
    }

    [TestCase("open"), Parallelizable]
    [TestCase("test")]
    public async Task ReceiveAsync_NoRecipient_Returns404AndIsLogged(string kind) {
        using AlertFixture fixture = await AlertFixture.CreateAsync(withRecipient: false);

        HttpStatusCode status = await fixture.PostAsync(AlertFixture.Body(AlertFixture.Incident(), kind == "test" ? "test" : "1.2"));

        Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
        Assert.That(await fixture.IncidentsAsync(), Is.Empty);
        Assert.That(fixture.Logged("event=alert.google-cloud.refused").Select(entry => (entry.Level, entry.Fields["Reason"])),
            Is.EqualTo(new[] { (LogLevel.Warning, (object?)"no_recipient") }));
    }

    [TestCase("garbage"), Parallelizable]
    [TestCase("{\"userId\":1}")]
    public async Task ReceiveAsync_StoredValueUnreadable_Returns503(string stored) {
        using AlertFixture fixture = await AlertFixture.CreateAsync();
        await fixture.StoreRawAsync(stored);

        HttpStatusCode status = await fixture.PostAsync(Open());

        Assert.That(status, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
        Assert.That(await fixture.IncidentsAsync(), Is.Empty);
        Assert.That(fixture.Logged("event=alert.google-cloud.failed").Select(entry => entry.Level), Is.EqualTo(new[] { LogLevel.Error }));
    }

    [Test, Parallelizable]
    public async Task StartAsync_EnvironmentValuesAndNoSetting_CopiesThem() {
        string database = await DatabaseWithOneUserAsync();
        LogCapture logs = new();

        using IHost host = await StartAsync(database, logs, "1", "teams");

        Assert.That(await StoredAsync(host), Is.EqualTo("{\"userId\":1,\"tag\":\"teams\"}"));
        Assert.That(CopyLogs(logs), Is.EqualTo(new[] { LogLevel.Information }));
    }

    [TestCase("{\"userId\":1,\"tag\":\"kept\"}"), Parallelizable]
    [TestCase("garbage")]
    public async Task StartAsync_SettingExists_EnvironmentIsIgnored(string stored) {
        string database = await DatabaseWithOneUserAsync(stored);
        LogCapture logs = new();

        using IHost host = await StartAsync(database, logs, "1", "teams");

        Assert.That(await StoredAsync(host), Is.EqualTo(stored));
        Assert.That(CopyLogs(logs), Is.Empty);
    }

    [TestCase("1", null), Parallelizable]
    [TestCase(null, "teams")]
    [TestCase("selene", "teams")]
    [TestCase("0", "teams")]
    [TestCase("9", "teams")]
    [TestCase(" 1", "teams")]
    [TestCase("1", "two words")]
    public async Task StartAsync_IncompleteEnvironmentValues_StartsWithAlertsOff(string? recipient, string? tag) {
        string database = await DatabaseWithOneUserAsync();
        LogCapture logs = new();

        using IHost host = await StartAsync(database, logs, recipient, tag);

        Assert.That(await StoredAsync(host), Is.Null);
        Assert.That(CopyLogs(logs), Is.EqualTo(new[] { LogLevel.Error }));
    }

    [Test, Parallelizable]
    public async Task StartAsync_NoEnvironmentValues_CopiesAndLogsNothing() {
        string database = await DatabaseWithOneUserAsync();
        LogCapture logs = new();

        using IHost host = await StartAsync(database, logs, null, null);

        Assert.That(await StoredAsync(host), Is.Null);
        Assert.That(CopyLogs(logs), Is.Empty);
    }
}
