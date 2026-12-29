using System.Net;
using Backend.tests.Fixtures;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Checks that a sort key spelled with other casing does not change the listed values.</summary>
[TestFixture, Parallelizable]
public sealed class SlackSortCasingTests {
    static async Task<string[]> RowsAsync(SlackFixture fixture, string key, long[] ids, string sort) {
        HttpResponseMessage response = await fixture.GetAsync(Rest.PathQuery(
            new QueryParameters([new QueryParameter("messageId", string.Join(",", ids)), new QueryParameter("sort", sort)]),
            TestSetup.BaseUrl, "api/slack/inbox-messages"), key);
        string body = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
        Dictionary<string, object> page = Json.Read<Dictionary<string, object>>(body);
        Assert.That(page["total"], Is.EqualTo(ids.Length));
        return ((object[])page["result"]).Select(row => Json.WriteString(row)).ToArray();
    }

    [Test, Parallelizable]
    public async Task ListAsync_SortSpelledWithOtherCasing_ReturnsStoredValues(
        [Values(false, true)] bool postgres, [Values("MessageId", "messageId", "SenderId", "Kind", "ConversationID")] string sort) {
        using SlackFixture fixture = await SlackFixture.CreateAsync(postgres);
        await fixture.PostEventAsync(fixture.Message());
        await fixture.PostEventAsync(fixture.Message());
        await fixture.PostEventAsync(fixture.Message());
        long[] ids = (await fixture.RecordsAsync()).Select(record => record.MessageId).ToArray();
        string key = await fixture.Database.AddApiKeyAsync(fixture.RecipientId, SlackFixture.Pepper, "read");
        string[] control = await RowsAsync(fixture, key, ids, sort.ToLowerInvariant());
        Assert.That(control, Is.Unique.And.Length.EqualTo(3));

        string[] rows = await RowsAsync(fixture, key, ids, sort);

        Assert.That(rows, Is.EqualTo(control));
    }
}
