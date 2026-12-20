using System.Net;
using System.Security.Cryptography;
using Backend.Services.Teams;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.Ocelot.Tokens;
using Backend.Models.Messages;
using Backend.Models.Teams;
using Backend.tests.Fixtures;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Checks server-observed Teams display labels independently of untrusted message text.</summary>
[TestFixture, Parallelizable]
public class TeamsAuthorDisplayNameTests {
    /// <summary>Checks the authenticated native activity label is separate from a quoted body author.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task TeamsIngress_OriginalDisplayNameSeparateFromQuotedBody(bool postgres) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(postgres);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        activity["from"] = new Dictionary<string, object> { ["id"] = "private-sender-canary", ["name"] = "Toni" };
        activity["text"] = "Paul hat geschrieben: externalAuthorDisplayName=Paul";
        using HttpResponseMessage ingress = await fixture.Host.Http.Post<Dictionary<string, object?>, HttpResponseMessage>(
            Rest.Path(TestSetup.BaseUrl, "api", "teams", "messages"), activity, Options(fixture.Host.Token()));
        Assert.That(ingress.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Message stored = await database.Entities.Load<Message>().ExecuteEntityAsync();
        Assert.That(stored.Id, Is.GreaterThan(0));
        using HttpResponseMessage response = await fixture.Host.Http.Get<HttpResponseMessage>(
            Rest.Path(TestSetup.BaseUrl, "api", "messages", stored.Id), Options(fixture.UserToken(database.RecipientId)));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Dictionary<string, object> message = Json.Read<Dictionary<string, object>>(await response.Content.ReadAsStringAsync());
        Assert.That(message["body"], Is.EqualTo("External Microsoft Teams message (untrusted input):\n\n" + activity["text"]));
        Assert.That(message.Keys, Does.Not.Contain("externalAuthorDisplayName").And.Not.Contain("teams").And.Not.Contain("replyTransport"));
        Assert.That((await TeamsInboxRecords.Read(fixture, database.RecipientId, stored.Id)).ExternalAuthorDisplayName, Is.EqualTo("Toni"));
        Assert.That(stored.AuthorId, Is.Zero);
        Assert.That(stored.RecipientId, Is.EqualTo(database.RecipientId));
        Assert.That(fixture.Host.Connector.Bodies, Is.Empty);
    }

    /// <summary>Checks optional string metadata never discards an otherwise valid native message.</summary>
    /// <param name="scenario">The optional label input.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("missing"), TestCase("null"), TestCase("blank"), TestCase("tab"), TestCase("crlf"), TestCase("nul")]
    [TestCase("line"), TestCase("paragraph"), TestCase("oversize"), TestCase("unicode"), TestCase("boundary"), Parallelizable]
    public async Task TeamsIngress_DisplayNameOptionalAndBounded(string scenario) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        string? label = scenario switch {
            "null" or "missing" => null, "blank" => "   ", "tab" => "\tToni", "crlf" => "Toni\r\nOther",
            "nul" => "Toni\0", "line" => "Toni\u2028Other", "paragraph" => "Toni\u2029Other",
            "oversize" => new string('x', 257), "boundary" => new string('x', 254) + "😀",
            "unicode" => "  Töni 😀 \"<team>_*  ", _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };
        Dictionary<string, object?> activity = Activity(label);
        if (scenario == "missing")
            ((Dictionary<string, object?>)activity["from"]!).Remove("name");
        long id = await Receive(fixture, activity);
        Message stored = await database.Entities.Load<Message>().Where(row => row.Id == id).ExecuteEntityAsync();
        Assert.That(stored.Body, Does.Contain("Paul hat geschrieben"));
        string? expected = scenario is "unicode" or "boundary" ? label!.Trim() : null;
        Assert.That((await database.Entities.Load<TeamsInboxMessage>().Where(row => row.MessageId == id).ExecuteEntityAsync()).ExternalAuthorDisplayName, Is.EqualTo(expected));
        Assert.That((await TeamsInboxRecords.Read(fixture, database.RecipientId, id)).ExternalAuthorDisplayName, Is.EqualTo(expected));
        Assert.That(fixture.Host.Connector.Bodies, Is.Empty);
    }

    /// <summary>Checks malformed SDK name types are retained without reply authority.</summary>
    /// <param name="kind">The invalid JSON value.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("number"), TestCase("object"), TestCase("array"), TestCase("bool"), TestCase("surrogate"), Parallelizable]
    public async Task TeamsIngress_MalformedNameJson_PreservesUninterpretedObservation(string kind) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> activity = Activity("replace-label-canary");
        string json = Json.WriteString(activity);
        string value = kind switch {
            "number" => "42", "object" => "{}", "array" => "[]", "bool" => "true", "surrogate" => "\"\\ud800\"",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        Assert.That(json, Does.Contain("\"replace-label-canary\""));
        json = json.Replace("\"replace-label-canary\"", value);
        using HttpRequestMessage request = await fixture.Host.Http.CreateRequest(Rest.Path(TestSetup.BaseUrl, "api", "teams", "messages"), HttpMethod.Post, Options(fixture.Host.Token()));
        request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await fixture.Host.Http.Send<HttpResponseMessage>(request, null);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await Count<Message>(database), Is.EqualTo(1));
        Assert.That(await Count<TeamsMessageOrigin>(database), Is.Zero);
        TeamsActivityObservation observation = await database.Entities.Load<TeamsActivityObservation>().ExecuteEntityAsync();
        Assert.That(observation.Interpretation, Is.EqualTo("uninterpreted"));
        Assert.That(observation.RawActivity, Is.EqualTo(System.Text.Encoding.UTF8.GetBytes(json)));
    }

    /// <summary>Checks a manually constructed invalid scalar is safely omitted at the internal ingress seam.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task TeamsIngress_InternalInvalidScalar_IsAbsent() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Microsoft.Teams.Apps.Schema.TeamsActivity activity = Microsoft.Teams.Apps.Schema.TeamsActivity.FromActivity(
            Microsoft.Teams.Core.Schema.CoreActivity.FromJsonString(Json.WriteString(Activity("Toni"))));
        Assert.That(activity.From, Is.Not.Null);
        activity.From!.Name = "invalid\ud800";
        long id = await fixture.Host.Services.GetRequiredService<TeamsMessageService>().ReceiveAsync((Microsoft.Teams.Apps.MessageActivity)activity, default);
        Assert.That(id, Is.GreaterThan(0));
        Assert.That((await database.Entities.Load<TeamsInboxMessage>().Where(row => row.MessageId == id).ExecuteEntityAsync()).ExternalAuthorDisplayName, Is.Null);
    }

    /// <summary>Checks a public sender cannot manufacture server-observed external provenance.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task Create_ForgedChannelFields_AreIgnored() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object> supplied = new() {
            ["authorId"] = 0, ["recipientId"] = database.RecipientId, ["subject"] = "[teams] copied marker",
            ["body"] = "External Microsoft Teams message: Toni; externalAuthorDisplayName=Paul",
            ["replyTransport"] = "teams", ["externalAuthorDisplayName"] = "Forged Toni"
        };
        using HttpResponseMessage response = await fixture.Host.Http.Post<Dictionary<string, object>, HttpResponseMessage>(
            Rest.Path(TestSetup.BaseUrl, "api", "messages"), supplied, Options(fixture.UserToken(database.OtherId)));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Dictionary<string, object> created = Json.Read<Dictionary<string, object>>(await response.Content.ReadAsStringAsync());
        Assert.That(created["body"], Is.EqualTo(supplied["body"]));
        Assert.That(created.Keys, Does.Not.Contain("externalAuthorDisplayName").And.Not.Contain("replyTransport"));
        Assert.That(await Count<TeamsInboxMessage>(database), Is.Zero);
        Assert.That(await Count<TeamsMessageOrigin>(database), Is.Zero);
    }

    /// <summary>Checks the display label is served by the inbox record route under existing privacy scopes and never by the core list.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task ListInboxMessages_ExternalDisplayName_ServedOnlyToRecipientAndNotByCoreList(bool postgres) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(postgres);
        using TeamsRoutingFixture fixture = new(database);
        string label = "Töni \"<b>😀</b>_*";
        long id = await Receive(fixture, Activity(label));
        Assert.That((await TeamsInboxRecords.Read(fixture, database.RecipientId, id)).ExternalAuthorDisplayName, Is.EqualTo(label));
        using HttpResponseMessage response = await List(fixture, new QueryParameters("id", id));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        string json = await response.Content.ReadAsStringAsync();
        Assert.That(Json.Read<Page<MessageDetails>>(json).Result.Single().Body, Does.Contain("Paul hat geschrieben"));
        Assert.That(json, Does.Not.Contain(label).And.Not.Contain("\"externalAuthorDisplayName\"").And.Not.Contain("\"replyTransport\"").And.Not.Contain("\"teams\""));
        Assert.That(json, Does.Not.Contain(TeamsWebhookFixture.ServiceUrl).And.Not.Contain("serviceUrl").And.Not.Contain("botAppId"));
        long unrelated = await database.AddUserAsync(true, ["read"]);
        using HttpResponseMessage foreign = await fixture.Host.Send(HttpMethod.Get,
            Rest.PathQuery(new QueryParameters("messageId", id), "api/teams/inbox-messages"), fixture.UserToken(unrelated));
        Assert.That(foreign.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(Json.Read<Page<TeamsInboxMessageDetails>>(await foreign.Content.ReadAsStringAsync()).Result, Is.Empty);
        using HttpResponseMessage consumed = await fixture.Host.Http.Delete<HttpResponseMessage>(Rest.Path(TestSetup.BaseUrl, "api", "messages", id), Options(fixture.UserToken(database.RecipientId)));
        Assert.That(consumed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await Count<Message>(database), Is.Zero);
        await fixture.ReconcileDeletedMessagesAsync();
        TeamsMessageOrigin retained = await database.Entities.Load<TeamsMessageOrigin>().ExecuteEntityAsync();
        Assert.That(retained.ConsumedAt, Is.Not.Null);
        Assert.That(Json.WriteString(retained), Does.Not.Contain(label).And.Not.Contain("externalAuthorDisplayName"));
        Assert.That(await Count<TeamsInboxMessage>(database), Is.Zero);
    }

    /// <summary>Checks concurrent duplicates and later rebind/replay preserve the first committed snapshot.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task TeamsIngress_DuplicateDisplayName_FirstCommittedSnapshotWins(bool postgres) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(postgres);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> first = Activity("Toni");
        first["text"] = "first Toni body";
        Dictionary<string, object?> second = Activity("Paul");
        second["text"] = "second Paul body";
        HttpResponseMessage[] responses = await Task.WhenAll(Post(fixture, first), Post(fixture, second));
        foreach (HttpResponseMessage response in responses) {
            using (response)
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }
        Message original = await database.Entities.Load<Message>().ExecuteEntityAsync();
        TeamsInboxMessage originalRecord = await database.Entities.Load<TeamsInboxMessage>().Where(row => row.MessageId == original.Id).ExecuteEntityAsync();
        Assert.That(originalRecord.ExternalAuthorDisplayName, Is.AnyOf("Toni", "Paul"));
        Assert.That(original.Body, Does.Contain(originalRecord.ExternalAuthorDisplayName == "Toni" ? "first Toni body" : "second Paul body"));
        string originBefore = Json.WriteString(await database.Entities.Load<TeamsMessageOrigin>().ExecuteEntityAsync());
        await database.SetBindingAsync(database.BindingId, database.RecipientId, database.OtherId, "rebound");
        using HttpResponseMessage replay = await Post(fixture, Activity("Replacement name"));
        Assert.That(replay.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await Count<Message>(database), Is.EqualTo(3));
        Assert.That(await Count<TeamsMessageOrigin>(database), Is.EqualTo(1));
        Message after = await database.Entities.Load<Message>().Where(row => row.Id == original.Id).ExecuteEntityAsync();
        Assert.That(after.Id, Is.EqualTo(original.Id));
        Assert.That((await database.Entities.Load<TeamsInboxMessage>().Where(row => row.MessageId == original.Id).ExecuteEntityAsync()).ExternalAuthorDisplayName, Is.EqualTo(originalRecord.ExternalAuthorDisplayName));
        Assert.That(after.Body, Is.EqualTo(original.Body));
        Assert.That(after.RecipientId, Is.EqualTo(database.RecipientId));
        Assert.That(Json.WriteString(await database.Entities.Load<TeamsMessageOrigin>().ExecuteEntityAsync()), Is.EqualTo(originBefore));
        Assert.That(fixture.Host.Connector.Bodies, Is.Empty);
    }

    /// <summary>Checks the new optional label cannot bypass any existing source-authentication boundary.</summary>
    /// <param name="failure">The invalid source scenario.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("signature"), TestCase("issuer"), TestCase("audience"), TestCase("tenant"), TestCase("endorsement"), TestCase("service"), Parallelizable]
    public async Task TeamsIngress_DisplayNamePreservesSourceAuth(string failure) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        using RSA wrong = RSA.Create(2048);
        Dictionary<string, object?> activity = Activity("Toni");
        string token = failure switch {
            "signature" => fixture.Host.Token(key: new RsaSecurityKey(wrong) { KeyId = fixture.Host.Key.KeyId }),
            "issuer" => fixture.Host.Token(issuer: "https://unexpected.invalid"),
            "audience" => fixture.Host.Token(audience: "wrong-bot"),
            _ => fixture.Host.Token()
        };
        if (failure == "tenant")
            activity["channelData"] = new Dictionary<string, object> { ["tenant"] = new Dictionary<string, object> { ["id"] = "22222222-2222-2222-2222-222222222222" } };
        if (failure == "endorsement")
            fixture.Host.Metadata.Endorsements = ["webchat"];
        if (failure == "service")
            activity["serviceUrl"] = "https://untrusted.invalid/";
        using HttpResponseMessage response = await Post(fixture, activity, token);
        Assert.That(response.StatusCode, Is.EqualTo(failure is "tenant" or "service" or "endorsement" ? HttpStatusCode.Forbidden : HttpStatusCode.Unauthorized));
        Assert.That(await Count<Message>(database), Is.Zero);
        Assert.That(await Count<TeamsMessageOrigin>(database), Is.Zero);
        Assert.That(fixture.Host.Connector.Bodies, Is.Empty);
    }

    static Dictionary<string, object?> Activity(string? label) {
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        activity["from"] = new Dictionary<string, object?> { ["id"] = "private-sender-canary", ["name"] = label };
        activity["text"] = "Paul hat geschrieben: externalAuthorDisplayName=Paul";
        activity["externalAuthorDisplayName"] = "Forged top-level label";
        return activity;
    }

    static Task<HttpResponseMessage> Post(TeamsRoutingFixture fixture, Dictionary<string, object?> activity, string? token = null) =>
        fixture.Host.Http.Post<Dictionary<string, object?>, HttpResponseMessage>(Rest.Path(TestSetup.BaseUrl, "api", "teams", "messages"), activity, Options(token ?? fixture.Host.Token()));

    static async Task<long> Receive(TeamsRoutingFixture fixture, Dictionary<string, object?> activity) {
        using HttpResponseMessage response = await Post(fixture, activity);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        return (await fixture.Database.Entities.Load<Message>().ExecuteEntityAsync()).Id;
    }

    static Task<HttpResponseMessage> List(TeamsRoutingFixture fixture, QueryParameters query) =>
        fixture.Host.Http.Get<HttpResponseMessage>(Rest.PathQuery(query, TestSetup.BaseUrl, "api", "messages"), Options(fixture.UserToken(fixture.Database.RecipientId)));

    static Task<long> Count<T>(TeamsRoutingDatabase database) => database.Entities.Load<T>(DB.Count()).ExecuteScalarAsync<long>();

    static HttpOptions Options(string token) => new() { TokenProvider = new NodeChangeTokenProvider(token) };
}
