using System.Net;
using System.Text;
using Backend.Models.Messages;
using Backend.tests.Fixtures;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Checks adjacent HTML attribute handling in the repaired public projection.</summary>
[TestFixture]
public class TeamsHtmlProjectionRegressionTests {
    /// <summary>Checks quoted attributes do not cause unrelated source-text mutation or expose private image routes.</summary>
    /// <param name="image">The supplied image element.</param>
    /// <param name="preserved">The ordinary supplied attribute content.</param>
    /// <returns>The asynchronous qualification.</returns>
    [TestCase("<img data-note=\"a src='ordinary source text'\" alt='😢' />", "ordinary source text")]
    [TestCase("<img data-note='>' src='https://image.invalid/private-one' alt='😢' />", ">")]
    [TestCase("<img src='https://image.invalid/private-one' srcset='https://image.invalid/private-two 2x' data-preserve='ordinary' alt='😢' />", "ordinary")]
    [TestCase("<img data-note=\"a src='ordinary source text' > alt='😂'\" src='https://image.invalid/private-one' srcset='https://image.invalid/private-two 2x' alt='😢' />", "ordinary source text")]
    [TestCase("<img data-src='ordinary source text' SRC = \"https://image.invalid/private-one\" SRCSET='https://image.invalid/private-two 2x' alt='😢' />", "ordinary source text")]
    [TestCase("<img src=https://image.invalid/private-one srcset=https://image.invalid/private-two data-preserve=ordinary alt=😢>", "ordinary")]
    [TestCase("<img src='https://image.invalid/private-one' src='https://image.invalid/private-two' data-preserve='ordinary' alt='😢' />", "ordinary")]
    [TestCase("<img disabled data-note='ordinary source text' alt='😢' />", "ordinary source text")]
    [TestCase("<span data-note=\"<img src='ordinary source text'>\"><img alt='😢' /></span>", "ordinary source text")]
    [TestCase("<img-data data-note='ordinary source text' alt='😂'></img-data><img alt='😢' />", "ordinary source text")]
    [TestCase("<!-- <img src='ordinary source text' alt='😂' /> --><img alt='😢' />", "ordinary source text")]
    public async Task ImageProjection_PreservesQuotedDataAndOmitsEverySourceAttribute(string image, string preserved) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        string first = TeamsWebhookFixture.ServiceUrl + "v3/attachments/qa-private-one/views/original";
        string second = TeamsWebhookFixture.ServiceUrl + "v3/attachments/qa-private-two/views/original";
        activity["text"] = "<span>before" + image.Replace("https://image.invalid/private-one", first).Replace("https://image.invalid/private-two", second) + "after</span>";
        activity["textFormat"] = "xml";
        activity["attachments"] = new[] {
            new Dictionary<string, object> { ["contentType"] = "image/png", ["contentUrl"] = first },
            new Dictionary<string, object> { ["contentType"] = "image/png", ["contentUrl"] = second }
        };
        using HttpResponseMessage accepted = await fixture.Host.PostBody(fixture.Host.Token(), new StringContent(Json.WriteString(activity), Encoding.UTF8, "application/json"));
        Assert.That(accepted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Message inbox = await database.Entities.Load<Message>().ExecuteEntityAsync();
        using HttpResponseMessage response = await fixture.Host.Send(HttpMethod.Get, Rest.Path("api/messages", inbox.Id, "teams/activity"), fixture.UserToken(database.RecipientId));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        TeamsActivityDetails view = Json.Read<TeamsActivityDetails>(await response.Content.ReadAsStringAsync());
        Assert.Multiple(() => {
            Assert.That(view.ReadableText, Is.EqualTo("before😢after"));
            Assert.That((string)view.Activity["text"], Does.Contain(preserved));
            Assert.That((string)view.Activity["text"], Does.Not.Contain("qa-private-"));
        });
    }
    /// <summary>Checks an image-like prefix or quoted tag cannot change plain-text interpretation.</summary>
    /// <param name="text">The supplied plain text.</param>
    /// <returns>The asynchronous qualification.</returns>
    [TestCase("before<img-data alt='😂'>after")]
    [TestCase("before<span data-note=\"<img alt='😂'>\">after</span>")]
    public async Task PlainText_RequiresActualImageTokenBeforeRichProjection(string text) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        activity["text"] = text;
        using HttpResponseMessage accepted = await fixture.Host.PostBody(fixture.Host.Token(), new StringContent(Json.WriteString(activity), Encoding.UTF8, "application/json"));
        Assert.That(accepted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Message inbox = await database.Entities.Load<Message>().ExecuteEntityAsync();
        using HttpResponseMessage response = await fixture.Host.Send(HttpMethod.Get, Rest.Path("api/messages", inbox.Id, "teams/activity"), fixture.UserToken(database.RecipientId));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        TeamsActivityDetails view = Json.Read<TeamsActivityDetails>(await response.Content.ReadAsStringAsync());
        Assert.That(view.ReadableText, Is.EqualTo(text));
        Assert.That(inbox.Body, Does.EndWith(text));
    }

}
