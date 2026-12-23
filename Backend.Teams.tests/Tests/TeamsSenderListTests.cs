using System.Net;
using System.Security.Cryptography;
using System.Text;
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

/// <summary>Who may send freely to Teams by the operator list and, while none counts, by the configured senders.</summary>
[TestFixture, Parallelizable]
public class TeamsSenderListTests {
    const string Nobody = "999999";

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

    static Task<HttpResponseMessage> Stage(TeamsRoutingFixture fixture, Guid id) {
        MultipartFormDataContent form = new();
        form.Add(new StringContent(Json.WriteString(Descriptor()), Encoding.UTF8, "application/json"), "metadata");
        form.Add(new ByteArrayContent(FileBytes), "file", "report.pdf");
        return fixture.Host.Send(HttpMethod.Put, Rest.Path("api/teams/messages", id.ToString("D"), "file"),
            fixture.UserToken(fixture.Database.RecipientId), form);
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

    /// <summary>Each state of the list decides for a listed user and for the built-in user 2.</summary>
    /// <param name="scenario">The list as it stands.</param>
    /// <param name="listedMay">Whether the user the list is about may send.</param>
    /// <param name="userTwoMay">Whether user 2 may send.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("without-user-two", true, false)]
    [TestCase("with-user-two", true, true)]
    [TestCase("absent", false, true)]
    [TestCase("owner-without-admin", false, true)]
    [TestCase("writable-by-everyone", false, true)]
    [TestCase("writable-by-organization", false, true)]
    [TestCase("two-lists", false, false)]
    [TestCase("not-text", false, false)]
    [TestCase("note-on-the-line", false, false), Parallelizable]
    public async Task AuthorizeSendAsync_SenderListState_DecidesWhoMaySend(string scenario, bool listedMay, bool userTwoMay) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Assert.That(database.BridgeId, Is.EqualTo(2));
        await database.Entities.Update<User>().Set(user => user.Enabled == true, user => user.Permissions == "[\"read\",\"write\"]")
            .Where(user => user.Id == database.BridgeId).ExecuteAsync();
        long listed = database.RecipientId;
        string content = listed.ToString();
        if (scenario == "with-user-two")
            await database.AddSenderListAsync($"{listed}\r\n {database.BridgeId}\t");
        if (scenario == "without-user-two")
            await database.AddSenderListAsync(content);
        if (scenario == "owner-without-admin")
            await database.AddSenderListAsync(content, listed);
        if (scenario == "writable-by-everyone")
            await database.AddSenderListAsync(content, access: NodeAccess.Read | NodeAccess.Write);
        if (scenario == "writable-by-organization")
            await database.AddSenderListAsync(content, access: NodeAccess.Read | NodeAccess.OrgWrite);
        if (scenario == "two-lists") {
            await database.AddSenderListAsync(content);
            await database.AddSenderListAsync(content);
        }
        if (scenario == "not-text")
            await database.AddSenderListAsync(content, contentType: "application/octet-stream");
        if (scenario == "note-on-the-line")
            await database.AddSenderListAsync($"{listed} # me");

        await MaySend(fixture, listed, listedMay);
        await MaySend(fixture, database.BridgeId, userTwoMay);
    }

    /// <summary>A configured sender loses the right as soon as a list without the user counts.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task MaySendAsync_ConfiguredSender_CountsOnlyWithoutList() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database, Configured(database.RecipientId));
        await MaySend(fixture, database.RecipientId, true);

        await database.AddSenderListAsync(Nobody);

        await MaySend(fixture, database.RecipientId, false);
    }

    /// <summary>A line added to or deleted from the list counts from the next send, receipt and file staging on.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task AuthorizeSendAsync_SenderListEdited_TakesEffectWithoutRestart() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        await Seed(fixture);
        long list = await database.AddSenderListAsync(Nobody);
        Guid id = Guid.NewGuid();
        await Status(await Send(fixture, Request(id)), HttpStatusCode.Forbidden, "send-forbidden");
        await Status(await Receipt(fixture, id), HttpStatusCode.Forbidden, "send-forbidden");
        await Status(await Stage(fixture, Guid.NewGuid()), HttpStatusCode.Forbidden, "send-forbidden");

        await database.SetContentAsync(list, $"{Nobody}\n{database.RecipientId}");
        await Status(await Send(fixture, Request(id)), HttpStatusCode.OK);
        await Status(await Receipt(fixture, id), HttpStatusCode.OK);
        await Status(await Stage(fixture, Guid.NewGuid()), HttpStatusCode.OK);

        await database.SetContentAsync(list, Nobody);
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
        long list = await database.AddSenderListAsync(database.RecipientId.ToString());
        Guid id = Guid.NewGuid();
        bool file = kind == "file";
        if (file)
            await Status(await Stage(fixture, id), HttpStatusCode.OK);
        revocation.OnNextTransaction(transaction =>
            database.SetContentAsync(list, Nobody, transaction: transaction).GetAwaiter().GetResult());

        await Status(await Send(fixture, Request(id, file)), HttpStatusCode.Forbidden, "send-forbidden");

        Assert.That(revocation.Pending, Is.False);
        Assert.That(await database.Entities.Load<TeamsSend>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
        Assert.That(fixture.Host.Connector.Methods, Is.Empty);
        if (file)
            Assert.That((await database.Entities.Load<TeamsFileTransfer>().ExecuteEntityAsync()).Stage, Is.EqualTo("ready"));
        await Status(await Send(fixture, Request(id, file)), HttpStatusCode.OK);
    }

    /// <summary>The worker stops a file transfer of a sender who was removed from the list.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public Task ProcessFileTransferAsync_SenderRemovedFromList_FailsWithoutNativeCall() => TransferAfterRightLost(false);

    /// <summary>The worker stops a file transfer of a listed sender whose account was disabled.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public Task ProcessFileTransferAsync_ListedSenderDisabled_FailsWithoutNativeCall() => TransferAfterRightLost(true);

    static async Task TransferAfterRightLost(bool disabled) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        await Seed(fixture);
        long list = await database.AddSenderListAsync(database.RecipientId.ToString());
        Guid id = Guid.NewGuid();
        await Status(await Stage(fixture, id), HttpStatusCode.OK);
        await Status(await Send(fixture, Request(id, true)), HttpStatusCode.OK);
        ITeamsFileTransferService files = fixture.Host.Services.GetRequiredService<ITeamsFileTransferService>();
        if (disabled)
            await Enable(database, false);
        else
            await database.SetContentAsync(list, Nobody);

        Assert.That(await files.ProcessFileTransferAsync(default), Is.True);

        await Enable(database, true);
        await database.SetContentAsync(list, database.RecipientId.ToString());
        using HttpResponseMessage response = await Receipt(fixture, id);
        TeamsSendReceipt receipt = Json.Read<TeamsSendReceipt>(await response.Content.ReadAsStringAsync());
        Assert.That(receipt.State, Is.EqualTo("failed"));
        Assert.That(receipt.File.ErrorCode, Is.EqualTo("authority-unavailable"));
        Assert.That(fixture.Host.Connector.Bodies, Is.Empty);
    }

    static Task<long> Enable(TeamsRoutingDatabase database, bool enabled) =>
        database.Entities.Update<User>().Set(user => user.Enabled == enabled).Where(user => user.Id == database.RecipientId).ExecuteAsync();

    /// <summary>An approval whose handler is not on the list cannot be dispatched and a click on its sent card decides nothing.</summary>
    /// <param name="postgres">Whether to use PostgreSQL.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task DispatchApproval_HandlerNotOnSenderList_IsInvalid(bool postgres) {
        using TeamsApprovalFixture fixture = await TeamsApprovalFixture.Create(postgres);
        string handler = fixture.Handler.UserId!.Value.ToString();
        long list = await fixture.Database.AddSenderListAsync(handler);
        TeamsApprovalRegistration sent = fixture.Manifest();
        TeamsApprovalRegistration waiting = fixture.Manifest();
        foreach (TeamsApprovalRegistration manifest in new[] { sent, waiting })
            await Status(await fixture.Send(HttpMethod.Post, "", fixture.Registrar, Json.WriteString(manifest)), HttpStatusCode.OK);
        await Status(await fixture.Send(HttpMethod.Put, "/" + sent.ApprovalId + "/messages/card", fixture.Handler), HttpStatusCode.OK);

        await fixture.Database.SetContentAsync(list, Nobody);

        TeamsApprovalView view = await View(fixture, waiting.ApprovalId);
        Assert.That(view.Eligibility.Reason, Is.EqualTo("binding_invalidated"));
        await Status(await fixture.Send(HttpMethod.Put, "/" + waiting.ApprovalId + "/messages/card", fixture.Handler),
            HttpStatusCode.Forbidden);
        Assert.That(fixture.Routing.Host.Connector.Methods, Has.Count.EqualTo(1));
        await Status(await fixture.Routing.Host.Post(fixture.Routing.Host.Token(),
            TeamsApprovalFixture.Activity("unlisted-click", sent.ApprovalId)), HttpStatusCode.OK);
        Assert.That((await View(fixture, sent.ApprovalId)).Decision, Is.Null);
        await fixture.Database.SetContentAsync(list, handler);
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

    /// <summary>A send the configured senders allow is logged and one the list allows is not.</summary>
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

        await database.AddSenderListAsync(database.RecipientId.ToString());
        await MaySend(fixture, database.RecipientId, true);
        Assert.That(capture.Messages.Count(message => message == expected), Is.EqualTo(1));
    }

    /// <summary>A user who is not listed still lists their own targets and people.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task ListTargets_CallerNotOnSenderList_StaysReadable() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        await Seed(fixture);
        await database.AddSenderListAsync(Nobody);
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
