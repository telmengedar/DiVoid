using System.Net;
using System.Text;
using Backend.Models.Messages;
using Backend.Models.Teams;
using Backend.tests.Fixtures;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Qualifies how the Teams message endpoints answer request bodies of the wrong shape.</summary>
[TestFixture, Parallelizable]
public class TeamsRequestBodyTests {
    static async Task<TeamsRoutingFixture> Fixture(TeamsRoutingDatabase database) {
        await database.SetSendersAsync(database.RecipientId);
        return new(database);
    }

    static Task<HttpResponseMessage> Post(TeamsRoutingFixture fixture, string path, byte[] body, string? token) {
        ByteArrayContent content = new(body);
        content.Headers.ContentType = new("application/json");
        return fixture.Host.Send(HttpMethod.Post, path, token, content);
    }

    static Task<HttpResponseMessage> Send(TeamsRoutingFixture fixture, byte[] body) =>
        Post(fixture, Rest.Path("api/teams/messages"), body, fixture.UserToken(fixture.Database.RecipientId));

    static async Task<long> Receive(TeamsRoutingFixture fixture) {
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        activity["conversation"] = new Dictionary<string, object> { ["id"] = "opaque;old-thread", ["conversationType"] = "channel" };
        ((Dictionary<string, object>)activity["channelData"]!)["channel"] = new Dictionary<string, object> { ["id"] = "containing-channel" };
        using HttpResponseMessage inbound = await fixture.Host.Post(fixture.Host.Token(), activity);
        Assert.That(inbound.StatusCode, Is.EqualTo(HttpStatusCode.OK), await inbound.Content.ReadAsStringAsync());
        return (await fixture.Database.Entities.Load<Message>().ExecuteEntityAsync()).Id;
    }

    static async Task Error(HttpResponseMessage response, HttpStatusCode status, string code) {
        using (response) {
            string wire = await response.Content.ReadAsStringAsync();
            Assert.That(response.StatusCode, Is.EqualTo(status), wire);
            Dictionary<string, object> error = Json.Read<Dictionary<string, object>>(wire);
            Assert.That(error["code"], Is.EqualTo(code));
            Assert.That(error["text"], Is.Not.Null.And.Not.Empty);
        }
    }

    /// <summary>A reply without a payload object is the caller's mistake and reaches no Connector.</summary>
    /// <param name="body">The raw request body.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(""), TestCase("null"), Parallelizable]
    public async Task Reply_BodyWithoutPayload_ReturnsBadRequest(string body) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(database);
        long id = await Receive(fixture);

        HttpResponseMessage response = await Post(fixture, Rest.Path("api/messages", id, "reply"), Encoding.UTF8.GetBytes(body),
            fixture.UserToken(database.RecipientId));

        await Error(response, HttpStatusCode.BadRequest, "badparameter");
        Assert.That(fixture.Host.Connector.Methods, Is.Empty);
    }

    /// <summary>A reply body which cannot be read is the caller's mistake and reaches no Connector.</summary>
    /// <param name="body">The raw request body.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("{"), TestCase("[]"), TestCase("\"file\""), Parallelizable]
    public async Task Reply_UnreadableBody_ReturnsBadRequest(string body) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(database);
        long id = await Receive(fixture);

        HttpResponseMessage response = await Post(fixture, Rest.Path("api/messages", id, "reply"), Encoding.UTF8.GetBytes(body),
            fixture.UserToken(database.RecipientId));

        await Error(response, HttpStatusCode.BadRequest, "badparameter");
        Assert.That(fixture.Host.Connector.Methods, Is.Empty);
    }

    /// <summary>A missing payload is judged before the recipient check.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task Reply_NullBodyFromNonRecipient_ReturnsBadRequest() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(database);
        long id = await Receive(fixture);

        HttpResponseMessage response = await Post(fixture, Rest.Path("api/messages", id, "reply"), "null"u8.ToArray(),
            fixture.UserToken(database.OtherId));

        await Error(response, HttpStatusCode.BadRequest, "badparameter");
    }

    /// <summary>A misspelled field inside a reply is refused with its path and reaches no Connector.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task ReadRequestBodyAsync_UnknownNestedFieldInReply_RefusesWithItsPath() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(database);
        long id = await Receive(fixture);

        HttpResponseMessage response = await Post(fixture, Rest.Path("api/messages", id, "reply"),
            "{\"body\":\"b\",\"mentions\":[{\"id\":\"a\",\"name\":\"A\",\"aadObjectId\":\"o\",\"text\":\"A\",\"extra\":1}]}"u8.ToArray(),
            fixture.UserToken(database.RecipientId));

        string wire = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), wire);
        Assert.That(Json.Read<Dictionary<string, object>>(wire)["text"], Is.EqualTo("Unknown fields in the request body: mentions[0].extra."));
        Assert.That(fixture.Host.Connector.Methods, Is.Empty);
    }

    /// <summary>Every way the send body fails to deserialize answers invalid-body.</summary>
    /// <param name="body">The raw request body.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(""), TestCase("null"), TestCase("\"file\""), TestCase("5"), TestCase("true"), TestCase("[]"), TestCase("{"), TestCase("}"),
     TestCase("{\"target\":\"x\"}"), TestCase("{\"target\":{\"conversationId\":{}}}"), TestCase("{\"mentions\":{}}"),
     TestCase("{\"mentions\":[1]}"), TestCase("{\"card\":5}"), TestCase("{\"file\":{\"size\":1e400}}"),
     TestCase("{\"file\":{\"size\":99999999999999999999}}"), Parallelizable]
    public async Task DispatchAsync_UnreadableSendBody_ReturnsInvalidBody(string body) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(database);

        HttpResponseMessage response = await Send(fixture, Encoding.UTF8.GetBytes(body));

        await Error(response, HttpStatusCode.BadRequest, "invalid-body");
        Assert.That(fixture.Host.Connector.Methods, Is.Empty);
    }

    /// <summary>A send body nested deep enough to overflow an unbounded reader answers invalid-body.</summary>
    /// <param name="opening">The text which opens one level.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("["), TestCase("{\"a\":"), Parallelizable]
    public async Task DispatchAsync_DeeplyNestedSendBody_ReturnsInvalidBody(string opening) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(database);
        string body = "{\"card\":" + string.Concat(Enumerable.Repeat(opening, 40000));

        HttpResponseMessage response = await Send(fixture, Encoding.UTF8.GetBytes(body));

        await Error(response, HttpStatusCode.BadRequest, "invalid-body");
        Assert.That(fixture.Host.Connector.Methods, Is.Empty);
    }

    /// <summary>A send body that is not UTF-8 answers invalid-body.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task DispatchAsync_SendBodyNotUtf8_ReturnsInvalidBody() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(database);
        await Receive(fixture);
        TeamsSendRequest request = new() {
            SendId = Guid.NewGuid().ToString("D"), Target = new() { ConversationId = "opaque;old-thread" }, Format = "markdown", Text = "#"
        };
        byte[] body = Encoding.UTF8.GetBytes(Json.WriteString(request));
        body[Array.IndexOf(body, (byte)'#')] = 0xff;

        HttpResponseMessage response = await Send(fixture, body);

        await Error(response, HttpStatusCode.BadRequest, "invalid-body");
        Assert.That(fixture.Host.Connector.Methods, Is.Empty);
    }

    /// <summary>A send body above the request limit keeps answering invalid-body.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task DispatchAsync_SendBodyAboveLimit_ReturnsInvalidBody() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(database);

        HttpResponseMessage response = await Send(fixture, Encoding.UTF8.GetBytes("{}" + new string(' ', 256 * 1024)));

        await Error(response, HttpStatusCode.BadRequest, "invalid-body");
    }

    /// <summary>A fault after a readable body stays a server error.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task DispatchAsync_FaultAfterBodyRead_ReturnsServerError() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(database);
        await Receive(fixture);
        TeamsSendRequest request = new() {
            SendId = Guid.NewGuid().ToString("D"), Target = new() { ConversationId = "opaque;old-thread" }, Format = "markdown", Text = "x"
        };
        database.Entities.DBClient.NonQuery("DROP TABLE teamstarget");

        HttpResponseMessage response = await Send(fixture, Encoding.UTF8.GetBytes(Json.WriteString(request)));

        string wire = await response.Content.ReadAsStringAsync();
        Assert.That(wire, Does.Not.Contain("teamstarget").IgnoreCase);
        Assert.That(Json.Read<Dictionary<string, object>>(wire)["text"], Does.StartWith("An unexpected error occurred. Error id: "));
        await Error(response, HttpStatusCode.InternalServerError, "unhandled");
    }

    /// <summary>Authentication and authorization answer before an unreadable send body is judged.</summary>
    /// <param name="authenticated">Whether a DiVoid caller outside the sender allow-list is presented.</param>
    /// <param name="expected">The authority status.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false, HttpStatusCode.Unauthorized), TestCase(true, HttpStatusCode.Forbidden), Parallelizable]
    public async Task DispatchAsync_UnreadableBodyWithoutAuthority_ReturnsAuthorityStatus(bool authenticated, HttpStatusCode expected) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(database);

        using HttpResponseMessage response = await Post(fixture, Rest.Path("api/teams/messages"), "\"file\""u8.ToArray(),
            authenticated ? fixture.UserToken(database.OtherId) : null);

        Assert.That(response.StatusCode, Is.EqualTo(expected));
    }
}
