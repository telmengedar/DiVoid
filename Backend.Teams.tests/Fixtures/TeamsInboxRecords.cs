using System.Net;
using Backend.Models.Teams;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Fixtures;

/// <summary>Reads Teams inbox records through the module route the way a client does.</summary>
public static class TeamsInboxRecords {
    /// <summary>Reads the inbox record of one message as its recipient.</summary>
    /// <param name="fixture">The routing host.</param>
    /// <param name="recipientId">The caller, who must be the message recipient.</param>
    /// <param name="messageId">The inbox message id.</param>
    /// <returns>The single record the route returned.</returns>
    public static async Task<TeamsInboxMessageDetails> Read(TeamsRoutingFixture fixture, long recipientId, long messageId) {
        using HttpResponseMessage response = await fixture.Host.Send(HttpMethod.Get,
            Rest.PathQuery(new QueryParameters("messageId", messageId), "api/teams/inbox-messages"), fixture.UserToken(recipientId));
        string body = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
        return Json.Read<Page<TeamsInboxMessageDetails>>(body).Result.Single();
    }
}
