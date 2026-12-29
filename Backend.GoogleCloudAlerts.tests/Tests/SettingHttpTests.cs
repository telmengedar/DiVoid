using System.Net;
using System.Text;
using Backend.Models;
using Backend.Models.Users;
using Backend.Modules;
using Backend.Services.Settings;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Entities;
using Microsoft.AspNetCore.TestHost;

namespace Backend.tests.Tests;

/// <summary>Reading and changing settings over HTTP, with the alert recipient as the declared setting.</summary>
[TestFixture, Parallelizable]
public sealed class SettingHttpTests {
    static string Value(long userId, string tag) => Json.WriteString(new Dictionary<string, object> {
        ["value"] = new Dictionary<string, object> { ["userId"] = userId, ["tag"] = tag }
    });

    static async Task<string> AdminKeyAsync(AlertFixture fixture) =>
        (await fixture.AddKeyAsync(fixture.RecipientId, "admin")).PlaintextKey;

    static Dictionary<string, object> Read(string body) => (Dictionary<string, object>)Json.Read(body);

    [TestCase("read"), Parallelizable]
    [TestCase("write")]
    [TestCase("enroll")]
    [TestCase("alert")]
    public async Task List_CallerWithoutAdmin_Returns403OnEveryCall(string permission) {
        using AlertFixture fixture = await AlertFixture.CreateAsync();
        string key = (await fixture.AddKeyAsync(fixture.SenderId, permission)).PlaintextKey;
        string? stored = await fixture.StoredAsync();

        HttpStatusCode[] statuses = [
            (await fixture.SettingsAsync(HttpMethod.Get, null, key)).Status,
            (await fixture.SettingsAsync(HttpMethod.Get, AlertFixture.SettingName, key)).Status,
            (await fixture.SettingsAsync(HttpMethod.Put, AlertFixture.SettingName, key, Value(fixture.SenderId, "other"))).Status,
            (await fixture.SettingsAsync(HttpMethod.Delete, AlertFixture.SettingName, key)).Status
        ];

        Assert.That(statuses, Is.All.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(await fixture.StoredAsync(), Is.EqualTo(stored));
    }

    [Test, Parallelizable]
    public async Task List_SettingNotSet_ShowsItWithoutValue() {
        using AlertFixture fixture = await AlertFixture.CreateAsync(withRecipient: false);

        (HttpStatusCode status, string body) = await fixture.SettingsAsync(HttpMethod.Get, null, await AdminKeyAsync(fixture));

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
        Dictionary<string, object> page = Read(body);
        Assert.That(page["total"], Is.EqualTo(1));
        Dictionary<string, object> setting = (Dictionary<string, object>)((object[])page["result"])[0];
        Assert.That(setting["name"], Is.EqualTo(AlertFixture.SettingName));
        Assert.That(setting["description"], Is.Not.Empty);
        Assert.That(setting.ContainsKey("value"), Is.False);
    }

    [Test, Parallelizable]
    public async Task Set_ValidValue_IsReadBackAndListed() {
        using AlertFixture fixture = await AlertFixture.CreateAsync(withRecipient: false);
        string key = await AdminKeyAsync(fixture);

        (HttpStatusCode put, string written) = await fixture.SettingsAsync(HttpMethod.Put, AlertFixture.SettingName, key, Value(fixture.SenderId, "ops"));
        (HttpStatusCode get, string read) = await fixture.SettingsAsync(HttpMethod.Get, AlertFixture.SettingName, key);
        (_, string listed) = await fixture.SettingsAsync(HttpMethod.Get, null, key);

        Assert.That((put, get), Is.EqualTo((HttpStatusCode.OK, HttpStatusCode.OK)));
        Assert.That(written, Is.EqualTo(read));
        Dictionary<string, object> value = (Dictionary<string, object>)Read(read)["value"];
        Assert.That((value["userId"], value["tag"]), Is.EqualTo(((object)fixture.SenderId, (object)"ops")));
        Assert.That(listed, Does.Contain("\"ops\""));
    }

    [Test, Parallelizable]
    public async Task Set_ReadRecordSentBack_IsAccepted() {
        using AlertFixture fixture = await AlertFixture.CreateAsync();
        string key = await AdminKeyAsync(fixture);
        (_, string read) = await fixture.SettingsAsync(HttpMethod.Get, AlertFixture.SettingName, key);

        (HttpStatusCode status, _) = await fixture.SettingsAsync(HttpMethod.Put, AlertFixture.SettingName, key, read);

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
    }

    [TestCase("{\"value\":{\"userId\":1}}", "tag"), Parallelizable]
    [TestCase("{\"value\":{\"tag\":\"ops\"}}", "userId")]
    [TestCase("{\"value\":{\"userId\":1,\"tag\":\"ops\",\"extra\":1}}", "extra")]
    [TestCase("{\"value\":{\"userId\":1,\"tag\":\"ops\"},\"extra\":1}", "extra")]
    [TestCase("{\"value\":{\"userId\":99,\"tag\":\"ops\"}}", "no enabled user")]
    [TestCase("{\"value\":{\"userId\":0,\"tag\":\"ops\"}}", "userId")]
    [TestCase("{\"value\":{\"userId\":-1,\"tag\":\"ops\"}}", "userId")]
    [TestCase("{\"value\":{\"userId\":\"1\",\"tag\":\"ops\"}}", "userId")]
    [TestCase("{\"value\":{\"userId\":1.7,\"tag\":\"ops\"}}", "userId")]
    [TestCase("{\"value\":{\"userId\":1,\"tag\":5}}", "tag")]
    [TestCase("{\"value\":{\"userId\":1,\"tag\":\"\"}}", "tag")]
    [TestCase("{\"value\":{\"userId\":1,\"tag\":\"two words\"}}", "tag")]
    [TestCase("{\"value\":{\"userId\":1,\"tag\":\"[ops]\"}}", "tag")]
    [TestCase("{\"value\":{\"userId\":1,\"tag\":\"a,b\"}}", "tag")]
    [TestCase("{\"value\":{\"userId\":1,\"tag\":\"a\\u0007b\"}}", "tag")]
    [TestCase("{\"value\":[1,\"ops\"]}", "object")]
    [TestCase("{\"value\":\"ops\"}", "object")]
    [TestCase("{\"value\":null}", "object")]
    [TestCase("{}", "object")]
    public async Task Set_InvalidValue_Returns400AndKeepsTheOldOne(string body, string reason) {
        using AlertFixture fixture = await AlertFixture.CreateAsync();
        string? stored = await fixture.StoredAsync();

        (HttpStatusCode status, string answer) = await fixture.SettingsAsync(HttpMethod.Put, AlertFixture.SettingName, await AdminKeyAsync(fixture), body);

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(answer, Does.Contain(reason));
        Assert.That(stored, Is.Not.Null);
        Assert.That(await fixture.StoredAsync(), Is.EqualTo(stored));
    }

    [Test, Parallelizable]
    public async Task Set_DisabledUser_Returns400AndKeepsTheOldOne() {
        using AlertFixture fixture = await AlertFixture.CreateAsync();
        long sender = fixture.SenderId;
        string key = await AdminKeyAsync(fixture);
        string? stored = await fixture.StoredAsync();
        await fixture.Database.Update<User>().Set(user => user.Enabled == false).Where(user => user.Id == sender).ExecuteAsync();

        (HttpStatusCode status, _) = await fixture.SettingsAsync(HttpMethod.Put, AlertFixture.SettingName, key, Value(sender, "ops"));

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(await fixture.StoredAsync(), Is.EqualTo(stored));
    }

    [TestCase(128, HttpStatusCode.OK), Parallelizable]
    [TestCase(129, HttpStatusCode.BadRequest)]
    public async Task Set_TagAtTheLimit_AcceptsUpToIt(int length, HttpStatusCode expected) {
        using AlertFixture fixture = await AlertFixture.CreateAsync();

        (HttpStatusCode status, _) = await fixture.SettingsAsync(HttpMethod.Put, AlertFixture.SettingName, await AdminKeyAsync(fixture),
            Value(fixture.RecipientId, new string('t', length)));

        Assert.That(status, Is.EqualTo(expected));
    }

    [Test, Parallelizable]
    public async Task Delete_Repeated_UnsetsOnceAndStaysSuccessful() {
        using AlertFixture fixture = await AlertFixture.CreateAsync();
        string key = await AdminKeyAsync(fixture);
        Assert.That(await fixture.StoredAsync(), Is.Not.Null);

        HttpStatusCode first = (await fixture.SettingsAsync(HttpMethod.Delete, AlertFixture.SettingName, key)).Status;
        HttpStatusCode second = (await fixture.SettingsAsync(HttpMethod.Delete, AlertFixture.SettingName, key)).Status;

        Assert.That((first, second), Is.EqualTo((HttpStatusCode.OK, HttpStatusCode.OK)));
        Assert.That(await fixture.StoredAsync(), Is.Null);
        Assert.That(fixture.Logged("event=setting.removed").Select(entry => entry.Fields["UserId"]), Is.EqualTo(new object[] { fixture.RecipientId }));
    }

    [Test, Parallelizable]
    public async Task Set_ByAdmin_LogsSettingAndUser() {
        using AlertFixture fixture = await AlertFixture.CreateAsync(withRecipient: false);

        await fixture.SettingsAsync(HttpMethod.Put, AlertFixture.SettingName, await AdminKeyAsync(fixture), Value(fixture.SenderId, "ops"));

        Assert.That(fixture.Logged("event=setting.set").Select(entry => (entry.Level, entry.Fields["Setting"], entry.Fields["UserId"])),
            Is.EqualTo(new[] { (LogLevel.Information, (object?)AlertFixture.SettingName, (object?)fixture.RecipientId) }));
    }

    [TestCase("embedding.model"), Parallelizable]
    [TestCase("guides.imported")]
    [TestCase("onboarding.node")]
    public async Task Get_InternalMetadata_IsNeitherListedNorWritable(string name) {
        using AlertFixture fixture = await AlertFixture.CreateAsync();
        string key = await AdminKeyAsync(fixture);
        await fixture.Database.Delete<Metadata>().Where(row => row.Name == name).ExecuteAsync();
        await fixture.Database.Insert<Metadata>().Columns(row => row.Name, row => row.Value).Values(name, "internal-fact").ExecuteAsync();

        (_, string listed) = await fixture.SettingsAsync(HttpMethod.Get, null, key);
        HttpStatusCode[] statuses = [
            (await fixture.SettingsAsync(HttpMethod.Get, name, key)).Status,
            (await fixture.SettingsAsync(HttpMethod.Put, name, key, "{\"value\":\"changed\"}")).Status,
            (await fixture.SettingsAsync(HttpMethod.Delete, name, key)).Status
        ];

        Assert.That(listed, Does.Contain(AlertFixture.SettingName).And.Not.Contain(name).And.Not.Contain("internal-fact"));
        Assert.That(statuses, Is.All.EqualTo(HttpStatusCode.NotFound));
        Assert.That(await fixture.StoredAsync(name), Is.EqualTo("internal-fact"));
    }

    [TestCase("garbage"), Parallelizable]
    [TestCase("{}")]
    [TestCase("")]
    public async Task Get_StoredValueUnreadable_Returns500(string stored) {
        using AlertFixture fixture = await AlertFixture.CreateAsync();
        await fixture.StoreRawAsync(stored);

        (HttpStatusCode status, _) = await fixture.SettingsAsync(HttpMethod.Get, AlertFixture.SettingName, await AdminKeyAsync(fixture));

        Assert.That(status, Is.EqualTo(HttpStatusCode.InternalServerError));
    }

    [Test, Parallelizable]
    public async Task List_OneStoredValueUnreadable_StillShowsTheOthers() {
        using AlertFixture fixture = await AlertFixture.CreateAsync(configureServices: services => services.AddTransient<Setting, TextSetting>());
        string key = await AdminKeyAsync(fixture);
        await fixture.SettingsAsync(HttpMethod.Put, TextSetting.SettingName, key, "{\"value\":\"kept\"}");
        await fixture.StoreRawAsync("garbage");

        (HttpStatusCode status, string body) = await fixture.SettingsAsync(HttpMethod.Get, null, key);

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
        Dictionary<string, object>[] listed = ((object[])Read(body)["result"]).Cast<Dictionary<string, object>>().ToArray();
        Assert.That(listed.Select(setting => setting["name"]), Is.EqualTo(new[] { AlertFixture.SettingName, TextSetting.SettingName }));
        Assert.That(listed[0].ContainsKey("value"), Is.False);
        Assert.That(listed[0]["error"], Does.Contain(AlertFixture.SettingName));
        Assert.That(listed[1]["value"], Is.EqualTo("kept"));
        Assert.That(listed[1].ContainsKey("error"), Is.False);
        Assert.That(fixture.Logged("event=setting.unreadable").Select(entry => (entry.Level, entry.Fields["Setting"])),
            Is.EqualTo(new[] { (LogLevel.Error, (object?)AlertFixture.SettingName) }));
    }

    [Test, Parallelizable]
    public async Task List_DatabaseFailsToRead_Returns500() {
        using AlertFixture fixture = await AlertFixture.CreateAsync();
        string key = await AdminKeyAsync(fixture);
        fixture.Database.DBClient.NonQuery("DROP TABLE metadata");

        (HttpStatusCode status, _) = await fixture.SettingsAsync(HttpMethod.Get, null, key);

        Assert.That(status, Is.EqualTo(HttpStatusCode.InternalServerError));
        Assert.That(fixture.Logged("event=setting.unreadable"), Is.Empty);
    }

    [Test, Parallelizable]
    public async Task Set_AuthenticationDisabled_StoresTheValue() {
        Dictionary<string, string?> configuration = AlertFixture.Configuration(TestRunDirectory.DatabasePath("settings-open-" + Guid.NewGuid().ToString("N")));
        configuration["Auth:Enabled"] = "false";
        using IHost host = TestSetup.CreateTestHost([new GoogleCloudAlertsModule()], _ => { }, configuration);
        await host.StartAsync();
        IEntityManager entities = host.Services.GetRequiredService<IEntityManager>();
        long userId = await entities.Insert<User>()
            .Columns(user => user.Name, user => user.Enabled, user => user.Permissions, user => user.CreatedAt)
            .Values("recipient", true, "[]", DateTime.UtcNow).ReturnID().ExecuteAsync();
        IHttpService http = new HttpService(host.GetTestServer().CreateHandler());
        using HttpRequestMessage request = new(HttpMethod.Put, Rest.Path(TestSetup.BaseUrl, "api/settings", AlertFixture.SettingName));
        request.Content = new StringContent(Value(userId, "ops"), Encoding.UTF8, "application/json");

        using HttpResponseMessage response = await http.Send<HttpResponseMessage>(request, null);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Metadata? stored = await entities.Load<Metadata>().Where(row => row.Name == AlertFixture.SettingName).ExecuteEntityAsync();
        Assert.That(stored?.Value, Is.EqualTo("{\"userId\":" + userId + ",\"tag\":\"ops\"}"));
    }
}
