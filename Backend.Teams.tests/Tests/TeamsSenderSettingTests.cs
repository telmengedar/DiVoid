using System.Net;
using System.Security.Cryptography;
using System.Text;
using Backend.Extensions;
using Backend.Models.Messages;
using Backend.Models.Nodes;
using Backend.Models.Teams;
using Backend.Models.Users;
using Backend.Services.Teams;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>Who may send freely to Teams by the setting and, while it is not set, by the configured senders.</summary>
[TestFixture, Parallelizable]
public class TeamsSenderSettingTests {
    const long Nobody = 999999;

    static readonly byte[] FileBytes = Encoding.UTF8.GetBytes("%PDF sender list");

    static Dictionary<string, string?> Configured(long userId) => new() { ["Teams:AllowedSenderIds:0"] = userId.ToString() };

    static MessageFileDescriptor Descriptor() => new() {
        Name = "report.pdf", ContentType = "application/pdf", Size = FileBytes.Length,
        Sha256 = Convert.ToHexString(SHA256.HashData(FileBytes)).ToLowerInvariant()
    };

    static TeamsSendRequest Request(Guid id, bool file = false) => new() {
        SendId = id.ToString("D"), Target = new() { ConversationId = "personal-1" }, Format = file ? "file" : "markdown",
        File = file ? Descriptor() : null, Text = "report"
    };

    static async Task Seed(TeamsRoutingFixture fixture) {
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        activity["conversation"] = new Dictionary<string, object> { ["id"] = "personal-1", ["conversationType"] = "personal" };
        using HttpResponseMessage response = await fixture.Host.Post(fixture.Host.Token(), activity);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        Assert.That(await fixture.Database.Entities.Load<TeamsTarget>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(1));
    }

    static Task<HttpResponseMessage> Send(TeamsRoutingFixture fixture, TeamsSendRequest request) =>
        fixture.Host.Send(HttpMethod.Post, Rest.Path("api/teams/messages"), fixture.UserToken(fixture.Database.RecipientId),
            new StringContent(Json.WriteString(request), Encoding.UTF8, "application/json"));

    static Task<HttpResponseMessage> Receipt(TeamsRoutingFixture fixture, Guid id, long? caller = null) =>
        fixture.Host.Send(HttpMethod.Get, Rest.Path("api/teams/messages", id.ToString("D")),
            fixture.UserToken(caller ?? fixture.Database.RecipientId));

    static Task<HttpResponseMessage> Stage(TeamsRoutingFixture fixture, Guid id) =>
        Upload(fixture, Rest.Path("api/teams/messages", id.ToString("D"), "file"));

    static Task<HttpResponseMessage> StageReply(TeamsRoutingFixture fixture, long message, Guid id) =>
        Upload(fixture, Rest.Path("api/messages", message, "replies", id.ToString("D"), "file"));

    static Task<HttpResponseMessage> Upload(TeamsRoutingFixture fixture, string address) {
        MultipartFormDataContent form = new();
        form.Add(new StringContent(Json.WriteString(Descriptor()), Encoding.UTF8, "application/json"), "metadata");
        form.Add(new ByteArrayContent(FileBytes), "file", "report.pdf");
        return fixture.Host.Send(HttpMethod.Put, address, fixture.UserToken(fixture.Database.RecipientId), form);
    }

    static async Task Status(HttpResponseMessage response, HttpStatusCode status, string? code = null) {
        using (response) {
            string body = await response.Content.ReadAsStringAsync();
            Assert.That(response.StatusCode, Is.EqualTo(status), body);
            if (code != null)
                Assert.That(Json.Read<Dictionary<string, object>>(body)["code"], Is.EqualTo(code));
        }
    }

    static async Task MaySend(TeamsRoutingFixture fixture, long userId, bool allowed) =>
        await Status(await Receipt(fixture, Guid.NewGuid(), userId), allowed ? HttpStatusCode.NotFound : HttpStatusCode.Forbidden,
            allowed ? "send-not-found" : "send-forbidden");

    /// <summary>Each state of the setting decides for a listed user and for the built-in user 2.</summary>
    /// <param name="scenario">The setting as it stands.</param>
    /// <param name="listedMay">Whether the user the setting is about may send.</param>
    /// <param name="userTwoMay">Whether user 2 may send.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("without-user-two", true, false)]
    [TestCase("with-user-two", true, true)]
    [TestCase("empty", false, false)]
    [TestCase("not-set", false, true)]
    [TestCase("former-node-only", false, true), Parallelizable]
    public async Task AuthorizeSendAsync_SettingState_DecidesWhoMaySend(string scenario, bool listedMay, bool userTwoMay) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Assert.That(database.BridgeId, Is.EqualTo(2));
        await database.Entities.Update<User>().Set(user => user.Enabled == true, user => user.Permissions == "[\"read\",\"write\"]")
            .Where(user => user.Id == database.BridgeId).ExecuteAsync();
        long listed = database.RecipientId;
        if (scenario == "with-user-two")
            await database.SetSendersAsync(listed, database.BridgeId);
        if (scenario == "without-user-two")
            await database.SetSendersAsync(listed);
        if (scenario == "empty")
            await database.SetSendersAsync();
        if (scenario == "former-node-only")
            await database.AddNodeAsync("teams-allowed-senders", listed.ToString());

        await MaySend(fixture, listed, listedMay);
        await MaySend(fixture, database.BridgeId, userTwoMay);
    }

    /// <summary>A sender setting stored over the settings endpoint decides, and deleting it brings the configured senders back.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task AuthorizeSendAsync_SendersSetOverTheEndpoint_ReplacesConfiguredSendersWhileSet() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database, Configured(database.RecipientId));
        string address = Rest.Path("api/settings", TeamsRoutingDatabase.SenderSetting);
        string administrator = fixture.UserToken(database.OtherId);

        await Status(await fixture.Host.Send(HttpMethod.Put, address, administrator,
            new StringContent("{\"value\":[" + database.OtherId + "]}", Encoding.UTF8, "application/json")), HttpStatusCode.OK);
        await MaySend(fixture, database.OtherId, true);
        await MaySend(fixture, database.RecipientId, false);
        await Status(await fixture.Host.Send(HttpMethod.Delete, address, administrator), HttpStatusCode.OK);
        await MaySend(fixture, database.RecipientId, true);
        await MaySend(fixture, database.OtherId, false);
    }

    /// <summary>A stored value which can not be read is an error and never falls back to the configured senders.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task MaySendAsync_StoredSendersUnreadable_Returns500() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database, Configured(database.RecipientId));
        await database.Entities.ReplaceMetadata(TeamsRoutingDatabase.SenderSetting, "garbage");

        await Status(await Receipt(fixture, Guid.NewGuid()), HttpStatusCode.InternalServerError);
    }

    /// <summary>A free file send which can not be authorized fails, and the worker goes on to the next transfer and then to its other work.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task ProcessFileTransferAsync_StoredSendersUnreadable_FailsFreeSendAndGoesOn() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using LogCapture capture = new();
        using TeamsRoutingFixture fixture = new(database, configureServices: services => services.AddLogging(logging => logging.AddProvider(capture)));
        await Seed(fixture);
        long message = (await database.Entities.Load<TeamsMessageOrigin>().ExecuteEntityAsync()).MessageId;
        await database.SetSendersAsync(database.RecipientId);
        Guid send = Guid.NewGuid();
        await Status(await Stage(fixture, send), HttpStatusCode.OK);
        await Status(await Send(fixture, Request(send, true)), HttpStatusCode.OK);
        Guid reply = Guid.NewGuid();
        await Status(await StageReply(fixture, message, reply), HttpStatusCode.OK);
        MessageReplyRequest answer = new() { ReplyId = reply.ToString("D"), Format = "file", File = Descriptor() };
        await Status(await fixture.Host.Send(HttpMethod.Post, Rest.Path("api/messages", message, "replies"), fixture.UserToken(database.RecipientId),
            new StringContent(Json.WriteString(answer), Encoding.UTF8, "application/json")), HttpStatusCode.OK);
        await database.Entities.ReplaceMetadata(TeamsRoutingDatabase.SenderSetting, "garbage");
        ITeamsFileTransferService files = fixture.Host.Services.GetRequiredService<ITeamsFileTransferService>();

        Assert.That(await files.ProcessFileTransferAsync(default), Is.True);
        Assert.That(await files.ProcessFileTransferAsync(default), Is.True);
        Assert.That(await files.ProcessFileTransferAsync(default), Is.False);

        Assert.That((await database.Entities.Load<TeamsFileTransfer>().Where(row => row.MessageId == 0).ExecuteEntityAsync()).Stage,
            Is.EqualTo("failed"));
        Assert.That((await database.Entities.Load<TeamsFileTransfer>().Where(row => row.MessageId == message).ExecuteEntityAsync()).Stage,
            Is.EqualTo("awaiting-consent"));
        Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(1));
        Assert.That(capture.Entries.Count(entry => entry.Level == LogLevel.Error && entry.Fields.ContainsKey("Operation")), Is.EqualTo(1));
    }

    /// <summary>A configured sender loses the right as soon as the setting is set without the user.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task MaySendAsync_ConfiguredSender_CountsOnlyWhileNotSet() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database, Configured(database.RecipientId));
        await MaySend(fixture, database.RecipientId, true);

        await database.SetSendersAsync(Nobody);

        await MaySend(fixture, database.RecipientId, false);
    }

    /// <summary>A user added to or removed from the setting counts from the next send, receipt and file staging on.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task AuthorizeSendAsync_SendersChanged_TakesEffectWithoutRestart() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        await Seed(fixture);
        await database.SetSendersAsync(Nobody);
        Guid id = Guid.NewGuid();
        await Status(await Send(fixture, Request(id)), HttpStatusCode.Forbidden, "send-forbidden");
        await Status(await Receipt(fixture, id), HttpStatusCode.Forbidden, "send-forbidden");
        await Status(await Stage(fixture, Guid.NewGuid()), HttpStatusCode.Forbidden, "send-forbidden");

        await database.SetSendersAsync(Nobody, database.RecipientId);
        await Status(await Send(fixture, Request(id)), HttpStatusCode.OK);
        await Status(await Receipt(fixture, id), HttpStatusCode.OK);
        await Status(await Stage(fixture, Guid.NewGuid()), HttpStatusCode.OK);

        await database.SetSendersAsync(Nobody);
        await Status(await Send(fixture, Request(Guid.NewGuid())), HttpStatusCode.Forbidden, "send-forbidden");
        await Status(await Receipt(fixture, id), HttpStatusCode.Forbidden, "send-forbidden");
        await Status(await Stage(fixture, Guid.NewGuid()), HttpStatusCode.Forbidden, "send-forbidden");
        Assert.That(fixture.Host.Connector.Methods, Has.Count.EqualTo(1));
    }

    /// <summary>A right removed inside the claim transaction refuses the send and leaves no row.</summary>
    /// <param name="postgres">Whether to use PostgreSQL.</param>
    /// <param name="kind">The kind of send which claims.</param>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task ClaimSend_RightLostBeforeTheClaim_LeavesNoRow([Values(false, true)] bool postgres,
        [Values("text", "file")] string kind) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(postgres);
        IEntityManager manager = TeamsClaimRevocation.Wrap(database.Entities, out TeamsClaimRevocation revocation);
        using TeamsRoutingFixture fixture = new(database, configureServices: services => {
            services.RemoveAll<IEntityManager>();
            services.AddSingleton(manager);
        });
        await Seed(fixture);
        await database.SetSendersAsync(database.RecipientId);
        Guid id = Guid.NewGuid();
        bool file = kind == "file";
        if (file)
            await Status(await Stage(fixture, id), HttpStatusCode.OK);
        revocation.OnNextTransaction(transaction =>
            database.SetSendersAsync(transaction, Nobody).GetAwaiter().GetResult());

        await Status(await Send(fixture, Request(id, file)), HttpStatusCode.Forbidden, "send-forbidden");

        Assert.That(revocation.Pending, Is.False);
        Assert.That(await database.Entities.Load<TeamsSend>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
        Assert.That(fixture.Host.Connector.Methods, Is.Empty);
        if (file)
            Assert.That((await database.Entities.Load<TeamsFileTransfer>().ExecuteEntityAsync()).Stage, Is.EqualTo("ready"));
        await Status(await Send(fixture, Request(id, file)), HttpStatusCode.OK);
    }

    /// <summary>The worker stops a file transfer of a sender who was removed from the setting.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public Task ProcessFileTransferAsync_SenderRemovedFromSetting_FailsWithoutNativeCall() => TransferAfterRightLost(false);

    /// <summary>The worker stops a file transfer of an allowed sender whose account was disabled.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public Task ProcessFileTransferAsync_ListedSenderDisabled_FailsWithoutNativeCall() => TransferAfterRightLost(true);

    static async Task TransferAfterRightLost(bool disabled) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        await Seed(fixture);
        await database.SetSendersAsync(database.RecipientId);
        Guid id = Guid.NewGuid();
        await Status(await Stage(fixture, id), HttpStatusCode.OK);
        await Status(await Send(fixture, Request(id, true)), HttpStatusCode.OK);
        ITeamsFileTransferService files = fixture.Host.Services.GetRequiredService<ITeamsFileTransferService>();
        if (disabled)
            await Enable(database, false);
        else
            await database.SetSendersAsync(Nobody);

        Assert.That(await files.ProcessFileTransferAsync(default), Is.True);

        await Enable(database, true);
        await database.SetSendersAsync(database.RecipientId);
        using HttpResponseMessage response = await Receipt(fixture, id);
        TeamsSendReceipt receipt = Json.Read<TeamsSendReceipt>(await response.Content.ReadAsStringAsync());
        Assert.That(receipt.State, Is.EqualTo("failed"));
        Assert.That(receipt.File.ErrorCode, Is.EqualTo("authority-unavailable"));
        Assert.That(fixture.Host.Connector.Bodies, Is.Empty);
    }

    static Task<long> Enable(TeamsRoutingDatabase database, bool enabled) =>
        database.Entities.Update<User>().Set(user => user.Enabled == enabled).Where(user => user.Id == database.RecipientId).ExecuteAsync();

    /// <summary>An approval whose handler the setting does not name cannot be dispatched and a click on its sent card decides nothing.</summary>
    /// <param name="postgres">Whether to use PostgreSQL.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task DispatchApproval_HandlerNotAllowedSender_IsInvalid(bool postgres) {
        using TeamsApprovalFixture fixture = await TeamsApprovalFixture.Create(postgres);
        long handler = fixture.Handler.UserId!.Value;
        await fixture.Database.SetSendersAsync(handler);
        TeamsApprovalRegistration sent = fixture.Manifest();
        TeamsApprovalRegistration waiting = fixture.Manifest();
        foreach (TeamsApprovalRegistration manifest in new[] { sent, waiting })
            await Status(await fixture.Send(HttpMethod.Post, "", fixture.Registrar, Json.WriteString(manifest)), HttpStatusCode.OK);
        await Status(await fixture.Send(HttpMethod.Put, "/" + sent.ApprovalId + "/messages/card", fixture.Handler), HttpStatusCode.OK);

        await fixture.Database.SetSendersAsync(Nobody);

        TeamsApprovalView view = await View(fixture, waiting.ApprovalId);
        Assert.That(view.Eligibility.Reason, Is.EqualTo("binding_invalidated"));
        await Status(await fixture.Send(HttpMethod.Put, "/" + waiting.ApprovalId + "/messages/card", fixture.Handler),
            HttpStatusCode.Forbidden);
        Assert.That(fixture.Routing.Host.Connector.Methods, Has.Count.EqualTo(1));
        await Status(await fixture.Routing.Host.Post(fixture.Routing.Host.Token(),
            TeamsApprovalFixture.Activity("unlisted-click", sent.ApprovalId)), HttpStatusCode.OK);
        Assert.That((await View(fixture, sent.ApprovalId)).Decision, Is.Null);
        await fixture.Database.SetSendersAsync(handler);
        await Status(await fixture.Routing.Host.Post(fixture.Routing.Host.Token(),
            TeamsApprovalFixture.Activity("listed-click", sent.ApprovalId)), HttpStatusCode.OK);
        Assert.That((await View(fixture, sent.ApprovalId)).Decision.Answer, Is.EqualTo("yes"));
    }

    static async Task<TeamsApprovalView> View(TeamsApprovalFixture fixture, string id) {
        using HttpResponseMessage response = await fixture.Send(HttpMethod.Get, "/" + id, fixture.Verifier);
        string body = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
        return Json.Read<TeamsApprovalView>(body);
    }

    /// <summary>A send the configured senders allow is logged and one the setting allows is not.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task MaySendAsync_FallbackDecides_IsLogged() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using LogCapture capture = new();
        using TeamsRoutingFixture fixture = new(database, Configured(database.RecipientId),
            services => services.AddLogging(logging => logging.AddProvider(capture)));
        string expected = $"event=teams.senders.fallback userId={database.RecipientId}";

        await MaySend(fixture, database.OtherId, false);
        Assert.That(capture.Messages.Count(message => message.StartsWith("event=teams.senders.", StringComparison.Ordinal)), Is.Zero);
        await MaySend(fixture, database.RecipientId, true);
        Assert.That(capture.Messages.Count(message => message == expected), Is.EqualTo(1));
        Assert.That(capture.Entries.Count(entry => entry.Level == LogLevel.Warning && entry.Fields.ContainsKey("UserId")), Is.EqualTo(1));

        await database.SetSendersAsync(database.RecipientId);
        await MaySend(fixture, database.RecipientId, true);
        Assert.That(capture.Messages.Count(message => message == expected), Is.EqualTo(1));
    }

    /// <summary>A user who may not send still lists their own targets and people.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task ListTargets_CallerNotAllowedSender_StaysReadable() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        await Seed(fixture);
        await database.SetSendersAsync(Nobody);
        await MaySend(fixture, database.RecipientId, false);

        foreach (string resource in new[] { "targets", "people" }) {
            using HttpResponseMessage response = await fixture.Host.Send(HttpMethod.Get, Rest.Path("api/teams", resource),
                fixture.UserToken(database.RecipientId));
            string body = await response.Content.ReadAsStringAsync();
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
            Assert.That(Json.Read<Dictionary<string, object>>(body)["total"], Is.EqualTo(1));
        }
    }
}
