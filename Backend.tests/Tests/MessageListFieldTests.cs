using System.Net;
using Backend.Models.Messages;
using Backend.Models.Users;
using Backend.Services.Messages;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Checks the core message list carries no channel fields and tolerates the retired field names.</summary>
[TestFixture, Parallelizable]
public class MessageListFieldTests {
    static readonly string[] CoreFields = ["id", "authorid", "recipientid", "subject", "body", "createdat"];
    static readonly string[] RetiredFields = ["replytransport", "externalauthordisplayname", "teams"];

    static async Task<(JwtAuthFixture Fixture, long UserId, long MessageId, HttpOptions Options)> Seed(LogCapture capture) {
        JwtAuthFixture fixture = new(configureServices: services => services.AddSingleton<ILoggerProvider>(capture));
        long userId = await fixture.EntityManager.Insert<User>()
            .Columns(user => user.Name, user => user.Email, user => user.Enabled, user => user.Permissions, user => user.CreatedAt)
            .Values("fields-" + Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N") + "@test.com", true, Json.WriteString(new[] { "read" }), DateTime.UtcNow).ReturnID().ExecuteAsync();
        MessageDetails created = await fixture.Services.GetRequiredService<IMessageService>().Create(userId, new MessageDetails { RecipientId = userId, Subject = "listed", Body = "listed body" });
        return (fixture, userId, created.Id!.Value, new HttpOptions { TokenProvider = new NodeChangeTokenProvider(fixture.MintToken(userId: userId)) });
    }

    static Task<HttpResponseMessage> List(JwtAuthFixture fixture, HttpOptions options, params string[] fields) {
        QueryParameters query = new();
        foreach (string field in fields)
            query.Add("fields", field);
        string path = fields.Length > 0 ? Rest.PathQuery(query, TestSetup.BaseUrl, "api", "messages") : Rest.Path(TestSetup.BaseUrl, "api", "messages");
        return fixture.HttpService().Get<HttpResponseMessage>(path, options);
    }

    static async Task<Dictionary<string, object>> Row(HttpResponseMessage response) {
        string body = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
        return Json.Read<Page<Dictionary<string, object>>>(body).Result.Single();
    }

    static string[] Warnings(LogCapture capture) => capture.Messages.Where(message => message.Contains("message.list.retiredfields")).ToArray();

    /// <summary>Checks a list row carries the requested fields only.</summary>
    /// <param name="field">The requested field.</param>
    /// <param name="key">The key the row has to carry.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("id", "id")]
    [TestCase("authorid", "authorId")]
    [TestCase("recipientid", "recipientId")]
    [TestCase("subject", "subject")]
    [TestCase("createdat", "createdAt")]
    [Parallelizable]
    public async Task ListPaged_FieldSubset_ReturnsOnlyLoadedFields(string field, string key) {
        (JwtAuthFixture fixture, _, _, HttpOptions options) = await Seed(new LogCapture());
        using (fixture) {
            using HttpResponseMessage response = await List(fixture, options, field);

            Dictionary<string, object> row = await Row(response);
            Assert.That(row.Keys, Is.EquivalentTo(new[] { key }));
        }
    }

    /// <summary>Checks a send without a positive recipient is refused as a bad request.</summary>
    /// <param name="body">The request body.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("{\"subject\":\"s\",\"body\":\"b\"}")]
    [TestCase("{\"recipientId\":null,\"subject\":\"s\",\"body\":\"b\"}")]
    [TestCase("{\"recipientId\":0,\"subject\":\"s\",\"body\":\"b\"}")]
    [TestCase("{\"recipientId\":-1,\"subject\":\"s\",\"body\":\"b\"}")]
    [Parallelizable]
    public async Task Create_WithoutPositiveRecipient_Returns400(string body) {
        (JwtAuthFixture fixture, _, _, _) = await Seed(new LogCapture());
        using (fixture) {
            long writerId = await fixture.EntityManager.Insert<User>()
                .Columns(user => user.Name, user => user.Email, user => user.Enabled, user => user.Permissions, user => user.CreatedAt)
                .Values("writer", "writer@test.com", true, Json.WriteString(new[] { "write" }), DateTime.UtcNow).ReturnID().ExecuteAsync();
            HttpOptions writer = new() { TokenProvider = new NodeChangeTokenProvider(fixture.MintToken(userId: writerId)) };

            using HttpResponseMessage response = await fixture.HttpService().Post<Dictionary<string, object>, HttpResponseMessage>(
                Rest.Path(TestSetup.BaseUrl, "api", "messages"), Json.Read<Dictionary<string, object>>(body), writer);

            string answer = await response.Content.ReadAsStringAsync();
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), answer);
            Assert.That(answer, Does.Contain("RecipientId must be a valid user id"));
        }
    }

    /// <summary>Checks the exact request of an old client is served with every core field valued and logs the caller once.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task List_RetiredFieldRequested_ServesRemainingFieldsAndLogsCaller() {
        LogCapture capture = new();
        (JwtAuthFixture fixture, long userId, long messageId, HttpOptions options) = await Seed(capture);
        using (fixture) {
            using HttpResponseMessage old = await List(fixture, options, [.. CoreFields, .. RetiredFields]);
            using HttpResponseMessage standard = await List(fixture, options);

            Dictionary<string, object> row = await Row(old);
            Assert.That(row.Keys, Is.EquivalentTo(new[] { "id", "authorId", "recipientId", "subject", "body", "createdAt" }));
            Assert.That(Convert.ToInt64(row["id"]), Is.EqualTo(messageId));
            Assert.That(Convert.ToInt64(row["authorId"]), Is.EqualTo(userId));
            Assert.That(Convert.ToInt64(row["recipientId"]), Is.EqualTo(userId));
            Assert.That(row["subject"], Is.EqualTo("listed"));
            Assert.That(row["body"], Is.EqualTo("listed body"));
            Assert.That(Convert.ToDateTime(row["createdAt"]), Is.GreaterThan(DateTime.UtcNow.AddMinutes(-5)));
            Assert.That(Warnings(capture), Has.Length.EqualTo(1));
            Assert.That(Warnings(capture)[0], Does.Contain("caller=" + userId).And.EndWith("fields=replytransport,externalauthordisplayname,teams"));
            string standardBody = await standard.Content.ReadAsStringAsync();
            Assert.That(standardBody, Does.Contain("listed"));
            Assert.That(standardBody.ToLowerInvariant(), Does.Not.Contain("teams").And.Not.Contain("replytransport").And.Not.Contain("externalauthordisplayname"));
            Assert.That(Warnings(capture), Has.Length.EqualTo(1));
        }
    }

    /// <summary>Checks retired names match regardless of case, as the field mapper does for every other name.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task List_RetiredFieldInMixedCase_ServesRemainingFields() {
        (JwtAuthFixture fixture, _, long messageId, HttpOptions options) = await Seed(new LogCapture());
        using (fixture) {
            using HttpResponseMessage response = await List(fixture, options, "Id", "Subject", "replyTransport", "TEAMS", "externalAuthorDisplayName");

            Dictionary<string, object> row = await Row(response);
            Assert.That(Convert.ToInt64(row["id"]), Is.EqualTo(messageId));
            Assert.That(row["subject"], Is.EqualTo("listed"));
        }
    }

    /// <summary>Checks a genuinely unknown field beside a retired one is still rejected and named.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task List_UnknownFieldBesideRetiredField_Returns400NamingUnknown() {
        (JwtAuthFixture fixture, _, _, HttpOptions options) = await Seed(new LogCapture());
        using (fixture) {
            using HttpResponseMessage control = await List(fixture, options, "id", "teams");
            using HttpResponseMessage response = await List(fixture, options, "id", "teams", "bogusfield");

            string body = await response.Content.ReadAsStringAsync();
            Assert.That(control.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), body);
            Assert.That(body, Does.Contain("bogusfield").And.Not.Contain("Unknown field 'teams'"));
        }
    }

    /// <summary>Checks a request naming only retired fields gets the same valued row as the default list.</summary>
    /// <param name="field">The retired field name.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("teams"), TestCase("replytransport"), TestCase("externalauthordisplayname"), Parallelizable]
    public async Task List_OnlyRetiredFieldsRequested_ServesDefaultFields(string field) {
        (JwtAuthFixture fixture, long userId, long messageId, HttpOptions options) = await Seed(new LogCapture());
        using (fixture) {
            using HttpResponseMessage standard = await List(fixture, options);
            using HttpResponseMessage response = await List(fixture, options, field);

            Dictionary<string, object> expected = await Row(standard);
            Assert.That(Convert.ToInt64(expected["id"]), Is.EqualTo(messageId));
            Assert.That(Convert.ToInt64(expected["authorId"]), Is.EqualTo(userId));
            Assert.That(expected["body"], Is.EqualTo("listed body"));
            Assert.That(await Row(response), Is.EqualTo(expected));
        }
    }
}
