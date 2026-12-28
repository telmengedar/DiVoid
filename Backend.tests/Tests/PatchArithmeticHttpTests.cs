using System.Net;
using Backend.Models.Auth;
using Backend.Models.Nodes;
using Backend.Models.Organizations;
using Backend.Models.Users;
using Backend.tests.Fixtures;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.AspNetCore.Services.Patches;
using Pooshit.Http;
using Pooshit.Json;
using static Backend.tests.Fixtures.OrganizationTestEnvironment;

namespace Backend.tests.Tests;

/// <summary>Checks which properties accept arithmetic patch operations.</summary>
[TestFixture, Parallelizable]
public class PatchArithmeticHttpTests {
    static readonly string[] Targets = [
        "NodeName", "NodeStatus", "NodeRefinement", "NodeSubstance", "LinkContext",
        "UserEmail", "UserPermissions", "KeyPermissions", "KeyExpiresAt", "OrganizationName"
    ];

    static IEnumerable<TestCaseData> RefusedCases() {
        foreach (bool postgres in new[] { false, true })
            foreach (string target in Targets)
                foreach (string op in new[] { "add", "remove", "flag", "unflag" })
                    yield return new TestCaseData(postgres, target, op).SetName($"Patch_{op}On{target}On{(postgres ? "Postgres" : "Sqlite")}_Returns400AndKeepsValue");
    }

    static async Task<HttpOptions> AdminAsync(NodeChangeFeedFixture graph) =>
        graph.Options(await graph.AddKeyAsync(graph.OwnerId, ["admin", "read", "write"]));

    static Task<HttpResponseMessage> PatchAsync(NodeChangeFeedFixture graph, HttpOptions options, string url, string path, string op, object value) =>
        graph.HttpService().Patch<PatchOperation[], HttpResponseMessage>(url, [new PatchOperation { Op = op, Path = path, Value = value }], options);

    static async Task<NodeDetails> NodeAsync(NodeChangeFeedFixture graph) => await graph.Nodes.CreateNode(
        new NodeDetails { Name = "abc", Type = "task", Status = "open", Refinement = "draft", Substance = "condensed", Severity = 6, X = 1.5 }, graph.OwnerId);

    static async Task<(string Url, string Path, Func<Task<string>> Stored)> TargetAsync(NodeChangeFeedFixture graph, HttpOptions options, string target) {
        switch (target) {
            case "LinkContext": {
                NodeDetails source = await NodeAsync(graph);
                NodeDetails other = await NodeAsync(graph);
                using HttpResponseMessage linked = await graph.HttpService().Post<long, HttpResponseMessage>(Url("nodes", source.Id.ToString(), "links"), other.Id, options);
                Assert.That(linked.IsSuccessStatusCode, Is.True);
                string url = Url("nodes", source.Id.ToString(), "links", other.Id.ToString());
                using HttpResponseMessage seeded = await PatchAsync(graph, options, url, "/context", "replace", "depends");
                Assert.That(seeded.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                return (url, "/context", async () => (await graph.Database.Load<NodeLink>().Where(link => link.SourceId == source.Id).ExecuteEntityAsync()).Context);
            }
            case "UserEmail":
            case "UserPermissions": {
                long user = await graph.AddUserAsync("[\"read\"]");
                await graph.Database.Update<User>().Set(row => row.Email == "a@b.test").Where(row => row.Id == user).ExecuteAsync();
                Func<Task<User>> load = () => graph.Database.Load<User>().Where(row => row.Id == user).ExecuteEntityAsync();
                return target == "UserEmail"
                    ? (Url("users", user.ToString()), "/email", async () => (await load()).Email)
                    : (Url("users", user.ToString()), "/permissions", async () => (await load()).Permissions);
            }
            case "KeyPermissions":
            case "KeyExpiresAt": {
                ApiKeyDetails key = await graph.AddKeyAsync(graph.OwnerId, ["read"]);
                DateTime expiry = new(2027, 3, 4, 5, 6, 7, DateTimeKind.Utc);
                await graph.Database.Update<ApiKey>().Set(row => row.ExpiresAt == expiry).Where(row => row.Id == key.Id).ExecuteAsync();
                Func<Task<ApiKey>> load = () => graph.Database.Load<ApiKey>().Where(row => row.Id == key.Id).ExecuteEntityAsync();
                return target == "KeyPermissions"
                    ? (Url("apikeys", key.Id.ToString()), "/permissions", async () => (await load()).Permissions)
                    : (Url("apikeys", key.Id.ToString()), "/expiresAt", async () => (await load()).ExpiresAt?.ToString("O"));
            }
            case "OrganizationName": {
                long id = await graph.Database.Insert<Organization>().Columns(row => row.Name).Values("acme").ReturnID().ExecuteAsync();
                return (Url("organizations", id.ToString()), "/name", async () => (await graph.Database.Load<Organization>().Where(row => row.Id == id).ExecuteEntityAsync()).Name);
            }
            default: {
                NodeDetails node = await NodeAsync(graph);
                Func<Task<Node>> load = () => graph.Database.Load<Node>(row => row.Name, row => row.Status, row => row.Refinement, row => row.Substance)
                    .Where(row => row.Id == node.Id).ExecuteEntityAsync();
                return target switch {
                    "NodeName" => (Url("nodes", node.Id.ToString()), "/name", async () => (await load()).Name),
                    "NodeStatus" => (Url("nodes", node.Id.ToString()), "/status", async () => (await load()).Status),
                    "NodeRefinement" => (Url("nodes", node.Id.ToString()), "/refinement", async () => (await load()).Refinement),
                    _ => (Url("nodes", node.Id.ToString()), "/substance", async () => (await load()).Substance)
                };
            }
        }
    }

    [TestCaseSource(nameof(RefusedCases)), Parallelizable]
    public async Task Patch_ArithmeticOnNonNumber_Returns400AndKeepsValue(bool postgres, string target, string op) {
        using NodeChangeFeedFixture graph = await NodeChangeFeedFixture.CreateAsync(postgres);
        HttpOptions options = await AdminAsync(graph);
        (string url, string path, Func<Task<string>> stored) = await TargetAsync(graph, options, target);
        string before = await stored();
        Assert.That(before, Is.Not.Empty);

        using HttpResponseMessage response = await PatchAsync(graph, options, url, path, op, path == "/permissions" ? new[] { "write" } : path == "/expiresAt" ? "2027-01-01T00:00:00Z" : "4");

        string body = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), body);
        Assert.That(Json.Read<ErrorResponse>(body).Text, Is.EqualTo($"'{path}' takes 'replace' only."));
        Assert.That(await stored(), Is.EqualTo(before));
    }

    [TestCase(false, "/severity", "add", 1, 7d), TestCase(true, "/severity", "add", 1, 7d)]
    [TestCase(false, "/severity", "remove", 1, 5d), TestCase(true, "/severity", "remove", 1, 5d)]
    [TestCase(false, "/severity", "flag", 1, 7d), TestCase(true, "/severity", "flag", 1, 7d)]
    [TestCase(false, "/severity", "unflag", 2, 4d), TestCase(true, "/severity", "unflag", 2, 4d)]
    [TestCase(false, "/x", "add", 2, 3.5d), TestCase(true, "/x", "add", 2, 3.5d)]
    [TestCase(false, "/x", "remove", 1, 0.5d), TestCase(true, "/x", "remove", 1, 0.5d)]
    [TestCase(false, "/access", "flag", 4, 7d), TestCase(true, "/access", "flag", 4, 7d)]
    [TestCase(false, "/access", "unflag", 2, 1d), TestCase(true, "/access", "unflag", 2, 1d)]
    [Parallelizable]
    public async Task Patch_ArithmeticOnNumber_StoresResult(bool postgres, string path, string op, int value, double expected) {
        using NodeChangeFeedFixture graph = await NodeChangeFeedFixture.CreateAsync(postgres);
        HttpOptions options = await AdminAsync(graph);
        NodeDetails node = await graph.Nodes.CreateNode(
            new NodeDetails { Name = "abc", Severity = 6, X = 1.5, Access = NodeAccess.Read | NodeAccess.Write }, graph.OwnerId);

        using HttpResponseMessage response = await PatchAsync(graph, options, Url("nodes", node.Id.ToString()), path, op, value);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        Node stored = await graph.Database.Load<Node>(row => row.Severity, row => row.X, row => row.Access).Where(row => row.Id == node.Id).ExecuteEntityAsync();
        double actual = path == "/severity" ? stored.Severity!.Value : path == "/x" ? stored.X : (int)stored.Access;
        Assert.That(actual, Is.EqualTo(expected));
    }
}
