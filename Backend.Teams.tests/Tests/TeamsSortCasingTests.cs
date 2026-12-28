using System.Net;
using Backend.Models.Teams;
using Backend.tests.Fixtures;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Checks that a sort key spelled with other casing does not change the listed values.</summary>
[TestFixture, Parallelizable]
public sealed class TeamsSortCasingTests {
    static async Task<string[]> RowsAsync(TeamsRoutingFixture fixture, string resource, string sort, params QueryParameter[] further) {
        using HttpResponseMessage response = await fixture.Host.Send(HttpMethod.Get,
            Rest.PathQuery(new QueryParameters([new QueryParameter("sort", sort), .. further]), "api/teams", resource),
            fixture.UserToken(fixture.Database.RecipientId));
        string body = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
        Dictionary<string, object> page = Json.Read<Dictionary<string, object>>(body);
        Assert.That(page["total"], Is.EqualTo(2));
        return ((object[])page["result"]).Select(row => Json.WriteString(row)).ToArray();
    }

    static async Task AssertSameRows(TeamsRoutingFixture fixture, string resource, string sort, params QueryParameter[] further) {
        string[] control = await RowsAsync(fixture, resource, sort.ToLowerInvariant(), further);
        Assert.That(control, Is.Unique.And.Length.EqualTo(2));

        string[] rows = await RowsAsync(fixture, resource, sort, further);

        Assert.That(rows, Is.EqualTo(control));
    }

    [Test, Parallelizable]
    public async Task ListTargets_SortSpelledWithOtherCasing_ReturnsStoredValues(
        [Values(false, true)] bool postgres, [Values("ConversationId", "TeamName", "Installed", "ChannelID")] string sort) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(postgres);
        using TeamsRoutingFixture fixture = new(database);
        foreach ((string name, bool installed) in new[] { ("alpha", false), ("bravo", true) })
            await database.Entities.Insert<TeamsTarget>()
                .Columns(row => row.Key, row => row.BotAppId, row => row.TenantId, row => row.RecipientId, row => row.Revision,
                    row => row.ConversationId, row => row.TeamName, row => row.ChannelId, row => row.Installed)
                .Values(name, TeamsWebhookFixture.ClientId, TeamsWebhookFixture.TenantId, database.RecipientId, 1L,
                    name + "-conversation", name + "-team", name + "-channel", installed)
                .ExecuteAsync();

        await AssertSameRows(fixture, "targets", sort);
    }

    [Test, Parallelizable]
    public async Task ListPeople_SortSpelledWithOtherCasing_ReturnsStoredValues(
        [Values(false, true)] bool postgres, [Values("DisplayName", "LastSeen", "UserId")] string sort) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(postgres);
        using TeamsRoutingFixture fixture = new(database);
        foreach ((string name, int day) in new[] { ("alpha", 2), ("bravo", 1) })
            await database.Entities.Insert<TeamsPerson>()
                .Columns(row => row.Key, row => row.BotAppId, row => row.TenantId, row => row.RecipientId, row => row.Revision,
                    row => row.UserId, row => row.DisplayName, row => row.LastSeen)
                .Values(name, TeamsWebhookFixture.ClientId, TeamsWebhookFixture.TenantId, database.RecipientId, 1L,
                    name + "-user", name + "-label", new DateTime(2026, 1, day, 0, 0, 0, DateTimeKind.Utc))
                .ExecuteAsync();

        await AssertSameRows(fixture, "people", sort);
    }

    [Test, Parallelizable]
    public async Task ListInboxMessages_SortSpelledWithOtherCasing_ReturnsStoredValues(
        [Values(false, true)] bool postgres, [Values("MessageId", "ExternalAuthorDisplayName")] string sort) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(postgres);
        using TeamsRoutingFixture fixture = new(database);
        foreach ((long id, string name) in new[] { (41L, "bravo"), (42L, "alpha") })
            await database.Entities.Insert<TeamsInboxMessage>()
                .Columns(row => row.MessageId, row => row.RecipientId, row => row.ExternalAuthorDisplayName)
                .Values(id, database.RecipientId, name).ExecuteAsync();

        await AssertSameRows(fixture, "inbox-messages", sort, new QueryParameter("messageId", "41,42"));
    }
}
