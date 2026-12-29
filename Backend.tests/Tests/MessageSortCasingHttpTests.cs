using System.Net;
using Backend.Models.Messages;
using Backend.tests.Fixtures;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Checks that a sort key spelled with other casing does not change the listed values.</summary>
[TestFixture, Parallelizable]
public class MessageSortCasingHttpTests {
    static readonly string[] Sorts = ["id", "ID", "Id", "Subject", "Body", "CreatedAt", "createdAt", "AuthorId", "RecipientID"];

    static IEnumerable<TestCaseData> SortCases() {
        foreach (bool postgres in new[] { false, true })
            foreach (string sort in Sorts)
                yield return new TestCaseData(postgres, sort).SetName($"ListPaged_Sort{sort}On{(postgres ? "Postgres" : "Sqlite")}_ReturnsStoredValuesInOrder");
    }

    static async Task<MessageDetails> InsertAsync(NodeChangeFeedFixture graph, long author, long recipient, string subject, DateTime createdAt) {
        string body = subject + " body";
        long id = await graph.Database.Insert<Message>()
            .Columns(message => message.AuthorId, message => message.RecipientId, message => message.Subject, message => message.Body, message => message.CreatedAt)
            .Values(author, recipient, subject, body, createdAt).ReturnID().ExecuteAsync();
        return new MessageDetails { Id = id, AuthorId = author, RecipientId = recipient, Subject = subject, Body = body, CreatedAt = createdAt };
    }

    static (long, long, long, string, string, DateTime) Values(MessageDetails message) =>
        (((long?) message.Id).Value, ((long?) message.AuthorId).Value, ((long?) message.RecipientId).Value, message.Subject, message.Body, ((DateTime?) message.CreatedAt).Value.ToUniversalTime());

    static IComparable Key(MessageDetails message, string sort) => sort.ToLowerInvariant() switch {
        "id" => message.Id,
        "authorid" => message.AuthorId,
        "recipientid" => message.RecipientId,
        "subject" => message.Subject,
        "body" => message.Body,
        _ => ((DateTime?) message.CreatedAt).Value.ToUniversalTime()
    };

    [TestCaseSource(nameof(SortCases)), Parallelizable]
    public async Task ListPaged_SortSpelledWithOtherCasing_ReturnsStoredValuesInOrder(bool postgres, string sort) {
        using NodeChangeFeedFixture graph = await NodeChangeFeedFixture.CreateAsync(postgres);
        long first = await graph.AddUserAsync();
        long second = await graph.AddUserAsync();
        DateTime start = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        MessageDetails[] stored = [
            await InsertAsync(graph, second, graph.OwnerId, "bravo", start.AddHours(2)),
            await InsertAsync(graph, graph.OwnerId, first, "charlie", start),
            await InsertAsync(graph, first, graph.OwnerId, "alpha", start.AddHours(1))
        ];
        QueryParameters query = new("sort", sort);
        query.Add("includeAuthored", "true");

        using HttpResponseMessage response = await graph.HttpService().Get<HttpResponseMessage>(
            Rest.PathQuery(query, TestSetup.BaseUrl, "api", "messages"), graph.Options());

        string body = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
        Page<MessageDetails> page = Json.Read<Page<MessageDetails>>(body);
        Assert.That(page.Total, Is.EqualTo(3));
        Assert.That(page.Result.Select(Values), Is.EquivalentTo(stored.Select(Values)));
        Assert.That(page.Result.Select(message => Key(message, sort)), Is.Ordered);
    }
}
