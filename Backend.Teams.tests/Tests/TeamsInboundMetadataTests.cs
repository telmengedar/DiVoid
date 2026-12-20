using System.Net;
using Backend.Models.Messages;
using Backend.Models.Teams;
using Backend.Models.Users;
using Backend.Services.Messages;
using Backend.Services.Teams;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Schemas;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>Exercises supplied-only Teams metadata and durable recipient-scoped observation directories.</summary>
[TestFixture, Parallelizable]
public class TeamsInboundMetadataTests {
    static Dictionary<string, object?> Channel(string conversation = "conversation-1", string activityId = "activity-1") {
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        activity["id"] = activityId;
        activity["conversation"] = new Dictionary<string, object> { ["id"] = conversation, ["conversationType"] = "channel" };
        activity["channelData"] = new Dictionary<string, object> {
            ["tenant"] = new Dictionary<string, object> { ["id"] = TeamsWebhookFixture.TenantId },
            ["team"] = new Dictionary<string, object> { ["id"] = "team-1", ["name"] = "Team label" },
            ["channel"] = new Dictionary<string, object> { ["id"] = conversation + "-channel", ["name"] = "Channel label" }
        };
        return activity;
    }

    static Dictionary<string, object> Data(Dictionary<string, object?> activity) => (Dictionary<string, object>)activity["channelData"]!;

    static async Task Post(TeamsRoutingFixture fixture, Dictionary<string, object?> activity) {
        using HttpResponseMessage response = await fixture.Host.Post(fixture.Host.Token(), activity);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
    }

    static Task<HttpResponseMessage> Get(TeamsRoutingFixture fixture, string path, long? caller = null) =>
        fixture.Host.Send(HttpMethod.Get, Rest.Path(path), fixture.UserToken(caller ?? fixture.Database.RecipientId));

    static async Task<T> Read<T>(HttpResponseMessage response) {
        using (response) {
            string body = await response.Content.ReadAsStringAsync();
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
            return Json.Read<T>(body);
        }
    }

    static Task<TeamsInboxMessage> Record(TeamsRoutingDatabase database, long messageId) =>
        database.Entities.Load<TeamsInboxMessage>().Where(row => row.MessageId == messageId).ExecuteEntityAsync();

    static Task<long> Count<T>(TeamsRoutingDatabase database) => database.Entities.Load<T>(DB.Count()).ExecuteScalarAsync<long>();

    /// <summary>Checks exact signed payload metadata reaches the inbox record route.</summary>
    /// <param name="postgres">The test scenario.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true)]
    [Parallelizable]
    public async Task TeamsMetadata_ChannelActivity_RoundTripsExactOptionalFields(bool postgres) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(postgres);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> activity = Channel();
        Data(activity)["replyChain"] = new Dictionary<string, object> { ["id"] = "opaque/root:1" };
        activity["from"] = new Dictionary<string, object> { ["id"] = "sender-1", ["aadObjectId"] = "aad-1", ["name"] = " <Toni> " };
        activity["entities"] = new[] {
            new Dictionary<string, object> { ["type"] = "mention", ["mentioned"] = new Dictionary<string, object> { ["id"] = "mention-1", ["aadObjectId"] = "aad-m", ["name"] = "Mention label" }, ["text"] = "<at>literal</at>" },
            new Dictionary<string, object> { ["type"] = "mention", ["mentioned"] = new Dictionary<string, object> { ["id"] = "mention-1", ["aadObjectId"] = "aad-m", ["name"] = "Mention label" }, ["text"] = "second" }
        };
        activity["attachments"] = new[] { new Dictionary<string, object> { ["contentType"] = "image/png", ["name"] = "image", ["contentUrl"] = "https://private.invalid/content", ["content"] = new Dictionary<string, object> { ["secret"] = "private-content" } } };
        await Post(fixture, activity);
        Message stored = await database.Entities.Load<Message>().ExecuteEntityAsync();
        TeamsInboxMessageDetails record = await TeamsInboxRecords.Read(fixture, database.RecipientId, stored.Id);
        Assert.That(record.Teams, Is.Not.Null);
        Assert.Multiple(() => {
            Assert.That(record.Teams.ConversationType, Is.EqualTo("channel"));
            Assert.That(record.Teams.ConversationId, Is.EqualTo("conversation-1"));
            Assert.That(record.Teams.ActivityId, Is.EqualTo("activity-1"));
            Assert.That(record.Teams.ThreadRootActivityId, Is.EqualTo("opaque/root:1"));
            Assert.That(record.Teams.TeamId, Is.EqualTo("team-1"));
            Assert.That(record.Teams.TeamName, Is.EqualTo("Team label"));
            Assert.That(record.Teams.ChannelId, Is.EqualTo("conversation-1-channel"));
            Assert.That(record.Teams.ChannelName, Is.EqualTo("Channel label"));
            Assert.That(record.Teams.From.Id, Is.EqualTo("sender-1"));
            Assert.That(record.Teams.From.AadObjectId, Is.EqualTo("aad-1"));
            Assert.That(record.Teams.From.Name, Is.EqualTo(" <Toni> "));
            Assert.That(record.Teams.Mentions.Select(row => row.Text), Is.EqualTo(new[] { "<at>literal</at>", "second" }));
            Assert.That(record.Teams.Mentions[0].AadObjectId, Is.EqualTo("aad-m"));
            Assert.That(record.Teams.Attachments.Single().Name, Is.EqualTo("image"));
            Assert.That(record.Teams.Attachments.Single().ContentType, Is.EqualTo("image/png"));
        });
        using HttpResponseMessage fields = await Get(fixture, Rest.PathQuery(new QueryParameters("messageId", stored.Id), "api/teams/inbox-messages"));
        string wire = await fields.Content.ReadAsStringAsync();
        Assert.That(fields.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(wire, Does.Contain("opaque/root:1"));
        Assert.That(wire, Does.Not.Contain("private.invalid").And.Not.Contain("private-content").And.Not.Contain("serviceUrl"));
        Assert.That(fixture.Host.Connector.Methods, Is.Empty);
        TeamsRegistryPage<TeamsPersonDetails> people = await Read<TeamsRegistryPage<TeamsPersonDetails>>(await Get(fixture, "api/teams/people"));
        Assert.That(people.Total, Is.EqualTo(2));
        Assert.That(people.Result.Single(row => row.UserId == "sender-1").DisplayName, Is.EqualTo(" <Toni> "));
    }

    /// <summary>Checks only an explicitly supplied channel reply-chain root is exported.</summary>
    /// <param name="type">The test scenario.</param>
    /// <param name="replyChain">The test scenario.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("channel", false), TestCase("channel", true), TestCase("personal", true), TestCase("groupChat", true)]
    [Parallelizable]
    public async Task TeamsMetadata_ThreadRoot_UsesOnlySuppliedChannelReference(string type, bool replyChain) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> activity = Channel("opaque;messageid=guessed");
        activity["conversation"] = new Dictionary<string, object> { ["id"] = "opaque;messageid=guessed", ["conversationType"] = type };
        activity["replyToId"] = "replied-to-not-known-root";
        if (replyChain)
            Data(activity)["replyChain"] = new Dictionary<string, object> { ["id"] = "explicit-root" };
        await Post(fixture, activity);
        Message stored = await database.Entities.Load<Message>().ExecuteEntityAsync();
        TeamsMessageMetadata snapshot = Json.Read<TeamsMessageMetadata>((await Record(database, stored.Id)).Metadata);
        Assert.That(snapshot.ThreadRootActivityId, Is.EqualTo(type == "channel" && replyChain ? "explicit-root" : null));
        Assert.That(snapshot.From.Name, Is.Null);
        Assert.That(snapshot.TeamName, Is.EqualTo("Team label"));
        Assert.That(snapshot.Attachments, Is.Null);
        Assert.That(snapshot.Mentions, Is.Null);
    }

    /// <summary>Checks ordinary message POST cannot forge the trusted metadata argument.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test]
    [Parallelizable]
    public async Task TeamsMetadata_IsServerOwned_AndOrdinaryMessagesRemainNull() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object> spoofed = new() {
            ["recipientId"] = database.OtherId, ["subject"] = "ordinary", ["body"] = "body",
            ["teams"] = new Dictionary<string, object> { ["conversationId"] = "spoof" }
        };
        using StringContent body = new(Json.WriteString(spoofed), System.Text.Encoding.UTF8, "application/json");
        MessageDetails sent = await Read<MessageDetails>(await fixture.Host.Send(HttpMethod.Post, Rest.Path("api/messages"),
            fixture.UserToken(database.RecipientId), body));
        Assert.That(sent.Id, Is.GreaterThan(0));
        Assert.That(await Count<TeamsInboxMessage>(database), Is.Zero);
        Assert.That(await Count<TeamsTarget>(database), Is.Zero);
        Assert.That(await Count<TeamsPerson>(database), Is.Zero);
    }

    /// <summary>Checks replay cannot rewrite snapshots or revive later removed installations.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test]
    [Parallelizable]
    public async Task TeamsMetadata_ReplayPreservesFirstSnapshot() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> original = Channel();
        await Post(fixture, original);
        Message first = await database.Entities.Load<Message>().ExecuteEntityAsync();
        TeamsInboxMessage firstRecord = await Record(database, first.Id);
        Dictionary<string, object?> removal = Channel(activityId: "removed");
        removal["type"] = "conversationUpdate";
        removal["membersRemoved"] = new[] { new Dictionary<string, object> { ["id"] = "28:" + TeamsWebhookFixture.ClientId } };
        await Post(fixture, removal);
        Assert.That((await database.Entities.Load<TeamsTarget>().ExecuteEntityAsync()).Installed, Is.False);
        original["from"] = new Dictionary<string, object> { ["id"] = "changed-sender", ["name"] = "Changed" };
        original["text"] = "changed body";
        await Post(fixture, original);
        Assert.That(await Count<Message>(database), Is.EqualTo(3));
        Assert.That(await Count<TeamsMessageOrigin>(database), Is.EqualTo(1));
        Assert.That((await Record(database, first.Id)).Metadata, Is.EqualTo(firstRecord.Metadata));
        Assert.That((await database.Entities.Load<TeamsTarget>().ExecuteEntityAsync()).Installed, Is.False);
        Assert.That(await Count<TeamsPerson>(database), Is.EqualTo(1));
    }

    /// <summary>Checks attachment-only inbox and registry observations survive host recreation.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test]
    [Parallelizable]
    public async Task TeamsRegistries_ObserveFromMentionsAndAttachmentOnlyMessage() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using (TeamsRoutingFixture fixture = new(database)) {
            Dictionary<string, object?> activity = Channel();
            activity["from"] = new Dictionary<string, object> { ["id"] = "sender-1", ["name"] = "Toni", ["aadObjectId"] = "aad-toni" };
            await Post(fixture, activity);
            Message stored = await database.Entities.Load<Message>().ExecuteEntityAsync();
            using HttpResponseMessage deleted = await fixture.Host.Send(HttpMethod.Delete, Rest.Path(Rest.Path("api/messages", stored.Id)), fixture.UserToken(database.RecipientId));
            Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            activity["id"] = "attachment-only";
            activity["text"] = "  ";
            activity["from"] = new Dictionary<string, object> { ["id"] = "sender-1" };
            activity["entities"] = new[] { new Dictionary<string, object> { ["type"] = "mention", ["mentioned"] = new Dictionary<string, object> { ["id"] = "sender-1" }, ["text"] = "mention" } };
            activity["attachments"] = new[] { new Dictionary<string, object> { ["contentType"] = "image/png" } };
            await Post(fixture, activity);
            Assert.That(await Count<Message>(database), Is.EqualTo(1));
            Assert.That(await Count<TeamsTarget>(database), Is.EqualTo(1));
            Assert.That(await Count<TeamsPerson>(database), Is.EqualTo(1));
            Assert.That(fixture.Host.Connector.Methods, Is.Empty);
        }
        using TeamsRoutingFixture restarted = new(database);
        TeamsRegistryPage<TeamsPersonDetails> page = await Read<TeamsRegistryPage<TeamsPersonDetails>>(await Get(restarted, "api/teams/people"));
        Assert.That(page.Total, Is.EqualTo(1));
        Assert.That(page.Result.Single().DisplayName, Is.EqualTo("Toni"));
        Assert.That(page.Result.Single().AadObjectId, Is.EqualTo("aad-toni"));
        Assert.That(page.Result.Single().LastSeen, Is.GreaterThan(DateTime.UtcNow.AddMinutes(-1)));
    }

    /// <summary>Checks scoped label updates, team-wide removals and timestamp ordering.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test]
    [Parallelizable]
    public async Task TeamsRegistries_BotLifecycleAndRename_UpdateOnlyQualifiedScope() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        await Post(fixture, Channel("c1", "a1"));
        await Post(fixture, Channel("c2", "a2"));
        Dictionary<string, object?> lifecycle = Channel("c1", "rename");
        lifecycle["type"] = "conversationUpdate";
        lifecycle["membersRemoved"] = new[] { new Dictionary<string, object> { ["id"] = "unrelated-member" } };
        Data(lifecycle)["team"] = new Dictionary<string, object> { ["id"] = "team-1", ["name"] = "Renamed team" };
        Data(lifecycle)["channel"] = new Dictionary<string, object> { ["id"] = "c1-channel", ["name"] = "Renamed channel" };
        await Post(fixture, lifecycle);
        TeamsTarget[] known = await Targets(database);
        Assert.That(known, Has.Length.EqualTo(2));
        Assert.That(known.All(row => row.Installed == true && row.TeamName == "Renamed team"), Is.True);
        Assert.That(known.Single(row => row.ConversationId == "c2").ChannelName, Is.EqualTo("Channel label"));
        lifecycle["id"] = "remove";
        lifecycle["timestamp"] = "2030-01-02T00:00:00Z";
        lifecycle["membersRemoved"] = new[] { new Dictionary<string, object> { ["id"] = "28:" + TeamsWebhookFixture.ClientId } };
        await Post(fixture, lifecycle);
        Assert.That((await Targets(database)).All(row => row.Installed == false), Is.True,
            string.Join(";", (await Targets(database)).Select(row => $"state={row.Installed} timestamp={row.InstallationAt:O} revision={row.Revision}")));
        lifecycle["id"] = "old-add";
        lifecycle["timestamp"] = "2030-01-01T00:00:00Z";
        lifecycle.Remove("membersRemoved");
        lifecycle["membersAdded"] = new[] { new Dictionary<string, object> { ["id"] = "28:" + TeamsWebhookFixture.ClientId } };
        await Post(fixture, lifecycle);
        Assert.That((await Targets(database)).All(row => row.Installed == false), Is.True,
            string.Join(";", (await Targets(database)).Select(row => $"state={row.Installed} timestamp={row.InstallationAt:O} revision={row.Revision}")));
        lifecycle["id"] = "new-add";
        lifecycle["timestamp"] = "2030-01-03T00:00:00Z";
        await Post(fixture, lifecycle);
        known = await Targets(database);
        Assert.That(known.Single(row => row.ConversationId == "c1").Installed, Is.True);
        Assert.That(known.Single(row => row.ConversationId == "c2").Installed, Is.False);
        Assert.That(await Count<Message>(database), Is.EqualTo(6));
        Assert.That(fixture.Host.Connector.Methods, Is.Empty);
    }

    static async Task<TeamsTarget[]> Targets(TeamsRoutingDatabase database) {
        List<TeamsTarget> result = new();
        await foreach (TeamsTarget target in database.Entities.Load<TeamsTarget>().ExecuteEntitiesAsync()) result.Add(target);
        return result.ToArray();
    }

    /// <summary>Checks events without bot membership do not guess installation or invent unnamed references.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test]
    [Parallelizable]
    public async Task TeamsRegistries_LifecycleWithoutMembership_LeavesInstallationUnknown() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> lifecycle = Channel();
        lifecycle["type"] = "conversationUpdate";
        await Post(fixture, lifecycle);
        Assert.That((await Targets(database)).Single().Installed, Is.Null);
        lifecycle["id"] = "label-only";
        lifecycle.Remove("conversation");
        Data(lifecycle)["team"] = new Dictionary<string, object> { ["id"] = "team-1", ["name"] = "new label" };
        await Post(fixture, lifecycle);
        Assert.That((await Targets(database)).Single().TeamName, Is.EqualTo("new label"));
        Assert.That(await Count<Message>(database), Is.EqualTo(2));
    }

    /// <summary>Checks pages remain scoped, deterministic and privately projected across a changed binding.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test]
    [Parallelizable]
    public async Task TeamsRegistries_PagesHaveScopedTotalsAndNoDuplicateRows() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        for (int i = 0; i < 3; ++i) {
            Dictionary<string, object?> activity = Channel("c" + i, "a" + i);
            activity["from"] = new Dictionary<string, object> { ["id"] = "person" + i };
            await Post(fixture, activity);
        }
        foreach (string resource in new[] { "targets", "people" }) {
            HashSet<string> rows = new();
            int? offset = 0;
            while (offset.HasValue) {
                QueryParameters query = new("count", 1);
                query.Add("continue", offset);
                using HttpResponseMessage response = await Get(fixture, Rest.PathQuery(query, "api/teams", resource));
                string wire = await response.Content.ReadAsStringAsync();
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), wire);
                TeamsRegistryPage<Dictionary<string, object>> page = Json.Read<TeamsRegistryPage<Dictionary<string, object>>>(wire);
                Assert.That(page.Total, Is.EqualTo(3));
                Assert.That(rows.Add(Json.WriteString(page.Result.Single())), Is.True);
                Assert.That(wire, Does.Not.Contain("serviceUrl").And.Not.Contain("botAppId").And.Not.Contain("sourceTargetKey").And.Not.Contain("recipientId"));
                offset = page.Continue;
            }
            Assert.That(rows, Has.Count.EqualTo(3));
            TeamsRegistryPage<Dictionary<string, object>> other = await Read<TeamsRegistryPage<Dictionary<string, object>>>(await Get(fixture, Rest.Path("api/teams", resource), database.OtherId));
            Assert.That(other.Total, Is.Zero);
        }
        await database.SetBindingAsync(database.BindingId, database.RecipientId, database.OtherId, "new-owner");
        await Post(fixture, Channel("c0", "new-owner-message"));
        TeamsRegistryPage<TeamsTargetDetails> original = await Read<TeamsRegistryPage<TeamsTargetDetails>>(await Get(fixture, "api/teams/targets"));
        TeamsRegistryPage<TeamsTargetDetails> rebound = await Read<TeamsRegistryPage<TeamsTargetDetails>>(await Get(fixture, "api/teams/targets", database.OtherId));
        Assert.That(original.Total, Is.EqualTo(3));
        Assert.That(rebound.Total, Is.EqualTo(1));
    }

    /// <summary>Checks private field/sort tricks and invalid paging cannot escape the read contract.</summary>
    /// <param name="resource">The test scenario.</param>
    /// <param name="query">The test scenario.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("targets", "fields=serviceurl"), TestCase("targets", "sort=botappid")]
    [TestCase("people", "fields=sourcetargetkey"), TestCase("people", "sort=recipientid")]
    [TestCase("targets", "count=0"), TestCase("people", "continue=-1"), TestCase("targets", "continue=bad")]
    [Parallelizable]
    public async Task TeamsRegistries_InvalidProjectionAndPaging_ReturnBadRequest(string resource, string query) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        await Post(fixture, Channel());
        using HttpResponseMessage response = await Get(fixture, Rest.PathQuery(new QueryParameters(query.Split('=')[0], query.Split('=')[1]), "api/teams", resource));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    /// <summary>Checks disabled/other bot/tenant boundaries after a successful positive observation.</summary>
    /// <param name="scenario">The test scenario.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("disabled"), TestCase("bot"), TestCase("tenant"), TestCase("integration-off")]
    [Parallelizable]
    public async Task TeamsRegistries_ReadsEnforceRecipientBotTenantAndPrivateProjection(string scenario) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        await Post(fixture, Channel());
        TeamsRegistryPage<TeamsTargetDetails> positive = await Read<TeamsRegistryPage<TeamsTargetDetails>>(await Get(fixture, "api/teams/targets"));
        Assert.That(positive.Total, Is.EqualTo(1));
        if (scenario == "disabled")
            await database.Entities.Update<User>().Set(row => row.Enabled == false).Where(row => row.Id == database.RecipientId).ExecuteAsync();
        if (scenario == "bot") {
            await database.Entities.Update<TeamsTarget>().Set(row => row.BotAppId == "other").ExecuteAsync();
            await database.Entities.Update<TeamsPerson>().Set(row => row.BotAppId == "other").ExecuteAsync();
        }
        Dictionary<string, string?> overrides = scenario == "tenant" ? new() { ["Teams:AllowedTenantIds:0"] = "d5e0d1e8-17a0-4dd4-a83b-52ae4e76a4ce" } :
            scenario == "integration-off" ? new() { ["Teams:Enabled"] = "false" } : new();
        using TeamsRoutingFixture request = new(database, overrides);
        foreach (string resource in new[] { "targets", "people" }) {
            using HttpResponseMessage response = await Get(request, Rest.Path("api/teams", resource));
            if (scenario == "disabled") Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            else if (scenario == "integration-off") Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            else {
                TeamsRegistryPage<Dictionary<string, object>> page = await Read<TeamsRegistryPage<Dictionary<string, object>>>(response);
                Assert.That(page.Total, Is.Zero);
                Assert.That(page.Result, Is.Empty);
            }
        }
    }

    /// <summary>Checks parallel first observations converge on unique scoped registry rows.</summary>
    /// <param name="postgres">The test scenario.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true)]
    [Parallelizable]
    public async Task TeamsRegistries_ConcurrentFirstObservation_Converges(bool postgres) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(postgres);
        using TeamsRoutingFixture fixture = new(database);
        await Task.WhenAll(Enumerable.Range(0, 3).Select(i => Post(fixture, Channel(activityId: "a" + i))));
        Assert.That(await Count<Message>(database), Is.EqualTo(3));
        Assert.That(await Count<TeamsMessageOrigin>(database), Is.EqualTo(3));
        Assert.That(await Count<TeamsTarget>(database), Is.EqualTo(1));
        Assert.That(await Count<TeamsPerson>(database), Is.EqualTo(1));
    }

    /// <summary>Checks repeated additive schema startup preserves populated messages and private reply receipts.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test]
    [Parallelizable]
    public async Task CreateOrUpdateSchema_RepeatedStartup_PreservesExistingMessagesAndReceipts() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        await Post(fixture, Channel());
        Message message = await database.Entities.Load<Message>().ExecuteEntityAsync();
        TeamsMessageOrigin origin = await database.Entities.Load<TeamsMessageOrigin>().ExecuteEntityAsync();
        await database.Entities.Update<TeamsMessageOrigin>().Set(row => row.ReplyState == TeamsReplyState.Unknown).ExecuteAsync();
        origin.ReplyState = TeamsReplyState.Unknown;
        SchemaService schema = new(database.Entities.DBClient);
        for (int i = 0; i < 2; ++i) {
            using Transaction transaction = database.Entities.Transaction();
            await schema.CreateOrUpdateSchema<Message>(transaction);
            await schema.CreateOrUpdateSchema<TeamsTarget>(transaction);
            await schema.CreateOrUpdateSchema<TeamsPerson>(transaction);
            transaction.Commit();
        }
        Assert.That(Json.WriteString(await database.Entities.Load<Message>().ExecuteEntityAsync()), Is.EqualTo(Json.WriteString(message)));
        Assert.That(Json.WriteString(await database.Entities.Load<TeamsMessageOrigin>().ExecuteEntityAsync()), Is.EqualTo(Json.WriteString(origin)));
        Assert.That(await Count<TeamsTarget>(database), Is.EqualTo(1));
    }
}
