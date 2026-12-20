using System.Net;
using Backend.Models.Messages;
using Backend.Models.Users;
using Backend.Services.Messages;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Checks the core message list carries no channel fields.</summary>
[TestFixture, Parallelizable]
public class MessageListFieldTests {
    /// <summary>Checks a channel field is rejected as a field and absent from the default list.</summary>
    /// <param name="field">The field name that used to expose Teams data.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("teams"), TestCase("replytransport"), TestCase("externalauthordisplayname"), Parallelizable]
    public async Task List_TeamsFieldRequested_Returns400(string field) {
        using JwtAuthFixture fixture = new();
        long userId = await fixture.EntityManager.Insert<User>()
            .Columns(user => user.Name, user => user.Email, user => user.Enabled, user => user.Permissions, user => user.CreatedAt)
            .Values("field-" + field, field + "@test.com", true, Json.WriteString(new[] { "read" }), DateTime.UtcNow).ReturnID().ExecuteAsync();
        await fixture.Services.GetRequiredService<IMessageService>().Create(userId, new MessageDetails { RecipientId = userId, Subject = "listed", Body = "body" });
        HttpOptions options = new() { TokenProvider = new NodeChangeTokenProvider(fixture.MintToken(userId: userId)) };
        IHttpService http = fixture.HttpService();

        using HttpResponseMessage control = await http.Get<HttpResponseMessage>(Rest.PathQuery(new QueryParameters("fields", "id,subject"), TestSetup.BaseUrl, "api", "messages"), options);
        using HttpResponseMessage standard = await http.Get<HttpResponseMessage>(Rest.Path(TestSetup.BaseUrl, "api", "messages"), options);
        using HttpResponseMessage requested = await http.Get<HttpResponseMessage>(Rest.PathQuery(new QueryParameters("fields", "id," + field), TestSetup.BaseUrl, "api", "messages"), options);

        string standardBody = await standard.Content.ReadAsStringAsync();
        Assert.That(control.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(standardBody, Does.Contain("listed"));
        Assert.That(standardBody.ToLowerInvariant(), Does.Not.Contain("teams").And.Not.Contain("replytransport").And.Not.Contain("externalauthordisplayname"));
        Assert.That(requested.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }
}
