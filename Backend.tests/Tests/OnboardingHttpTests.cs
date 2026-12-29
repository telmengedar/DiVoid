#nullable enable
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using Backend.Models;
using Backend.Models.Nodes;
using Backend.Models.Onboarding;
using Backend.Models.Users;
using Backend.tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.AspNetCore.Services.Patches;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Info;

namespace Backend.tests.Tests;

/// <summary>Checks the onboarding page over HTTP with authentication enabled.</summary>
[TestFixture, Parallelizable]
public class OnboardingHttpTests {
    static async Task<(JwtAuthFixture Fixture, LogCapture Log, string Admin)> Start() {
        LogCapture log = new();
        JwtAuthFixture fixture = new(configureServices: services => services.AddSingleton<ILoggerProvider>(log));
        return (fixture, log, await CreateCaller(fixture, "admin", "read", "write"));
    }

    static async Task<string> CreateCaller(JwtAuthFixture fixture, params string[] permissions) {
        long userId = await fixture.EntityManager.Insert<User>()
            .Columns(user => user.Name, user => user.Email, user => user.Enabled, user => user.Permissions, user => user.CreatedAt)
            .Values("onboarding-" + Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N") + "@test.invalid", true, Json.WriteString(permissions), DateTime.UtcNow)
            .ReturnID().ExecuteAsync();
        return fixture.MintToken(userId: userId);
    }

    static async Task<HttpResponseMessage> Send(JwtAuthFixture fixture, HttpMethod method, string url, string? token, HttpContent? content = null) {
        IHttpService http = fixture.HttpService();
        using HttpRequestMessage request = await http.CreateRequest(url, method, null);
        if (token != null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = content;
        return await http.Send<HttpResponseMessage>(request, null);
    }

    static StringContent JsonBody<T>(T body) => new(Json.WriteString(body, JsonOptions.RestApi), Encoding.UTF8, "application/json");

    static async Task<long> CreateNode(JwtAuthFixture fixture, string token, string name, string? text, NodeAccess access = NodeAccess.Read, string contentType = "text/markdown") {
        using HttpResponseMessage created = await Send(fixture, HttpMethod.Post, Rest.Path(TestSetup.BaseUrl, "api/nodes"), token,
            JsonBody(new NodeDetails { Type = "documentation", Name = name, Access = access }));
        string body = await created.Content.ReadAsStringAsync();
        Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
        long nodeId = Json.Read<NodeDetails>(body).Id!.Value;
        if (text != null)
            await WriteContent(fixture, token, nodeId, text, contentType);
        return nodeId;
    }

    static async Task WriteContent(JwtAuthFixture fixture, string token, long nodeId, string text, string contentType) {
        ByteArrayContent body = new(Encoding.UTF8.GetBytes(text));
        body.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        using HttpResponseMessage written = await Send(fixture, HttpMethod.Post, Rest.Path(TestSetup.BaseUrl, "api/nodes", nodeId.ToString(), "content"), token, body);
        Assert.That(written.StatusCode, Is.EqualTo(HttpStatusCode.OK), await written.Content.ReadAsStringAsync());
    }

    static Task<HttpResponseMessage> Choose(JwtAuthFixture fixture, string? token, long nodeId)
        => Send(fixture, HttpMethod.Put, Rest.Path(TestSetup.BaseUrl, "api/onboarding"), token, JsonBody(new OnboardingParameters { NodeId = nodeId }));

    static Task<HttpResponseMessage> Read(JwtAuthFixture fixture)
        => Send(fixture, HttpMethod.Get, Rest.Path(TestSetup.BaseUrl, "api/onboarding"), null);

    static async Task<HttpResponseMessage> ReadWith(JwtAuthFixture fixture, string header, string value) {
        IHttpService http = fixture.HttpService();
        using HttpRequestMessage request = await http.CreateRequest(Rest.Path(TestSetup.BaseUrl, "api/onboarding"), HttpMethod.Get, null);
        request.Headers.Add(header, value);
        return await http.Send<HttpResponseMessage>(request, null);
    }

    static async Task ChooseAccepted(JwtAuthFixture fixture, string token, long nodeId) {
        using HttpResponseMessage chosen = await Choose(fixture, token, nodeId);
        Assert.That(chosen.StatusCode, Is.EqualTo(HttpStatusCode.OK), await chosen.Content.ReadAsStringAsync());
    }

    static async Task AssertServes(JwtAuthFixture fixture, string text) {
        using HttpResponseMessage page = await Read(fixture);
        string body = await page.Content.ReadAsStringAsync();
        Assert.That(page.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That(body, Is.EqualTo(text));
    }

    static async Task AssertNoPage(JwtAuthFixture fixture) {
        using HttpResponseMessage page = await Read(fixture);
        string body = await page.Content.ReadAsStringAsync();
        Assert.That(page.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), body);
        Assert.That(Json.Read<ErrorResponse>(body).Text, Is.EqualTo("There is no onboarding page"));
    }

    static async Task AssertNoPageSilently(JwtAuthFixture fixture, LogCapture log) {
        int before = Problems(log);
        await AssertNoPage(fixture);
        Assert.That(Problems(log), Is.EqualTo(before));
    }

    static int Problems(LogCapture log) => log.Entries.Count(entry => entry.Level >= LogLevel.Warning);

    static async Task<string?> Stored(JwtAuthFixture fixture, string name)
        => (await fixture.EntityManager.Load<Metadata>().Where(m => m.Name == name).ExecuteEntityAsync())?.Value;

    [Test, Parallelizable]
    public async Task GetPage_WithoutLogin_ServesOnlyTheBody() {
        (JwtAuthFixture fixture, LogCapture log, string admin) = await Start();
        using (fixture) {
            long nodeId = await CreateNode(fixture, admin, "Getting started", "# Welcome\nGrüße\n");
            await ChooseAccepted(fixture, admin, nodeId);
            int before = Problems(log);

            using HttpResponseMessage page = await Read(fixture);

            Assert.That(page.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await page.Content.ReadAsByteArrayAsync(), Is.EqualTo(Encoding.UTF8.GetBytes("# Welcome\nGrüße\n")));
            Assert.That(page.Content.Headers.ContentType!.ToString(), Is.EqualTo("text/markdown; charset=utf-8"));
            Assert.That(page.Headers.Concat(page.Content.Headers).Select(header => header.Key),
                Is.SubsetOf(new[] { "Content-Type", "Content-Length", "Vary" }));
            Assert.That(Problems(log), Is.EqualTo(before));
        }
    }

    [TestCase(true), TestCase(false), Parallelizable]
    public async Task GetPage_BrowserPageLoad_RedirectsToSiteRoot(bool chosen) {
        (JwtAuthFixture fixture, _, string admin) = await Start();
        using (fixture) {
            if (chosen)
                await ChooseAccepted(fixture, admin, await CreateNode(fixture, admin, "page", "welcome"));

            using HttpResponseMessage page = await ReadWith(fixture, "Sec-Fetch-Dest", "document");

            Assert.That(page.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
            Assert.That(page.Headers.Location!.OriginalString, Is.EqualTo("/"));
        }
    }

    [TestCase("Accept", "*/*"), TestCase("Accept", "text/html"), TestCase("Sec-Fetch-Dest", "empty"), Parallelizable]
    public async Task GetPage_WithoutPageLoadHeader_ServesMarkdown(string header, string value) {
        (JwtAuthFixture fixture, _, string admin) = await Start();
        using (fixture) {
            await ChooseAccepted(fixture, admin, await CreateNode(fixture, admin, "page", "# Welcome"));

            using HttpResponseMessage page = await ReadWith(fixture, header, value);

            string body = await page.Content.ReadAsStringAsync();
            Assert.That(page.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
            Assert.That(body, Is.EqualTo("# Welcome"));
            Assert.That(page.Content.Headers.ContentType!.ToString(), Is.EqualTo("text/markdown; charset=utf-8"));
        }
    }

    [TestCase(true, "document", HttpStatusCode.Redirect), TestCase(true, "empty", HttpStatusCode.OK), TestCase(false, "empty", HttpStatusCode.NotFound), Parallelizable]
    public async Task GetPage_AnyAnswer_VariesByFetchDestination(bool chosen, string destination, HttpStatusCode expected) {
        (JwtAuthFixture fixture, _, string admin) = await Start();
        using (fixture) {
            if (chosen)
                await ChooseAccepted(fixture, admin, await CreateNode(fixture, admin, "page", "welcome"));

            using HttpResponseMessage page = await ReadWith(fixture, "Sec-Fetch-Dest", destination);

            Assert.That(page.StatusCode, Is.EqualTo(expected), await page.Content.ReadAsStringAsync());
            Assert.That(page.Headers.Vary, Does.Contain("Sec-Fetch-Dest"));
        }
    }

    [Test, Parallelizable]
    public async Task GetPage_NothingChosen_Returns404WithoutLogging() {
        (JwtAuthFixture fixture, LogCapture log, _) = await Start();
        using (fixture) {
            await AssertNoPageSilently(fixture, log);
        }
    }

    [Test, Parallelizable]
    public async Task GetPage_ContentEdited_ServesTheNewText() {
        (JwtAuthFixture fixture, _, string admin) = await Start();
        using (fixture) {
            long nodeId = await CreateNode(fixture, admin, "page", "first");
            await ChooseAccepted(fixture, admin, nodeId);
            await AssertServes(fixture, "first");

            await WriteContent(fixture, admin, nodeId, "second", "text/markdown");

            await AssertServes(fixture, "second");
        }
    }

    [TestCase(NodeAccess.Write), TestCase(NodeAccess.OrgWrite), Parallelizable]
    public async Task GetPage_NodeOpenedForWriting_Returns404(NodeAccess opened) {
        (JwtAuthFixture fixture, LogCapture log, string admin) = await Start();
        using (fixture) {
            long nodeId = await CreateNode(fixture, admin, "page", "trusted");
            await ChooseAccepted(fixture, admin, nodeId);
            await AssertServes(fixture, "trusted");

            using HttpResponseMessage patched = await Send(fixture, HttpMethod.Patch, Rest.Path(TestSetup.BaseUrl, "api/nodes", nodeId.ToString()), admin,
                JsonBody(new[] { new PatchOperation { Op = "replace", Path = "/access", Value = (int)(NodeAccess.Read | opened) } }));
            Assert.That(patched.StatusCode, Is.EqualTo(HttpStatusCode.OK), await patched.Content.ReadAsStringAsync());
            await AssertNoPageSilently(fixture, log);
        }
    }

    [Test, Parallelizable]
    public async Task GetPage_NodeDeleted_Returns404WithoutLogging() {
        (JwtAuthFixture fixture, LogCapture log, string admin) = await Start();
        using (fixture) {
            long nodeId = await CreateNode(fixture, admin, "page", "short lived");
            await ChooseAccepted(fixture, admin, nodeId);
            await AssertServes(fixture, "short lived");

            using HttpResponseMessage deleted = await Send(fixture, HttpMethod.Delete, Rest.Path(TestSetup.BaseUrl, "api/nodes", nodeId.ToString()), admin);
            Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.OK), await deleted.Content.ReadAsStringAsync());
            await AssertNoPageSilently(fixture, log);
        }
    }

    [TestCase(null), TestCase("image/png"), Parallelizable]
    public async Task GetPage_ContentNotText_Returns404WithoutLogging(string? contentType) {
        (JwtAuthFixture fixture, LogCapture log, string admin) = await Start();
        using (fixture) {
            long nodeId = await CreateNode(fixture, admin, "page", contentType == null ? null : "binary", contentType: contentType ?? "text/markdown");
            await ChooseAccepted(fixture, admin, nodeId);

            await AssertNoPageSilently(fixture, log);
        }
    }

    [TestCase("text/plain"), TestCase("text/markdown; charset=utf-8"), TestCase("application/json"), Parallelizable]
    public async Task GetPage_TextContentType_ServesAsMarkdown(string contentType) {
        (JwtAuthFixture fixture, _, string admin) = await Start();
        using (fixture) {
            long nodeId = await CreateNode(fixture, admin, "page", "typed", contentType: contentType);
            await ChooseAccepted(fixture, admin, nodeId);

            using HttpResponseMessage page = await Read(fixture);

            string body = await page.Content.ReadAsStringAsync();
            Assert.That(page.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
            Assert.That(body, Is.EqualTo("typed"));
            Assert.That(page.Content.Headers.ContentType!.ToString(), Is.EqualTo("text/markdown; charset=utf-8"));
        }
    }

    [Test, Parallelizable]
    public async Task SetPageNode_OtherMetadataStored_WritesOnlyTheOnboardingEntry() {
        (JwtAuthFixture fixture, _, string admin) = await Start();
        using (fixture) {
            await fixture.EntityManager.Insert<Metadata>().Columns(m => m.Name, m => m.Value).Values("embedding.model", "recorded-model").ExecuteAsync();
            long first = await CreateNode(fixture, admin, "first", "first page");
            long second = await CreateNode(fixture, admin, "second", "second page");

            await ChooseAccepted(fixture, admin, first);
            string? afterFirst = await Stored(fixture, "onboarding.node");
            await ChooseAccepted(fixture, admin, second);

            Assert.That(afterFirst, Is.EqualTo(first.ToString()));
            Assert.That(await Stored(fixture, "onboarding.node"), Is.EqualTo(second.ToString()));
            Assert.That(await Stored(fixture, "embedding.model"), Is.EqualTo("recorded-model"));
        }
    }

    [Test, Parallelizable]
    public async Task SetPageNode_ConcurrentFirstChoice_ReplacesTheWinner() {
        using SqliteConnection connection = new("Data Source=:memory:");
        connection.Open();
        IDBClient client = ClientFactory.Create(connection, new SQLiteInfo());
        EntityManager direct = new(client);
        long winner = 0;
        bool competed = false;
        using JwtAuthFixture fixture = new(new EntityManager(MetadataInsertRaceClient.Wrap(client, async () => {
            await direct.Insert<Metadata>().Columns(m => m.Name, m => m.Value).Values("onboarding.node", winner.ToString()).ExecuteAsync();
            competed = true;
        })));
        string admin = await CreateCaller(fixture, "admin", "read", "write");
        winner = await CreateNode(fixture, admin, "winner", "winner page");
        long nodeId = await CreateNode(fixture, admin, "late", "late page");

        await ChooseAccepted(fixture, admin, nodeId);

        Assert.That(competed, Is.True);
        await AssertServes(fixture, "late page");
    }

    [Test, Parallelizable]
    public async Task SetPageNode_InsertFailsWithoutWinner_Returns500() {
        using SqliteConnection connection = new("Data Source=:memory:");
        connection.Open();
        bool attempted = false;
        using JwtAuthFixture fixture = new(new EntityManager(MetadataInsertRaceClient.Wrap(ClientFactory.Create(connection, new SQLiteInfo()), () => {
            attempted = true;
            throw new SqliteException("boom", 1);
        })));
        string admin = await CreateCaller(fixture, "admin", "read", "write");
        long nodeId = await CreateNode(fixture, admin, "page", "never chosen");

        using HttpResponseMessage failed = await Choose(fixture, admin, nodeId);

        Assert.That(attempted, Is.True);
        Assert.That(failed.StatusCode, Is.EqualTo(HttpStatusCode.InternalServerError), await failed.Content.ReadAsStringAsync());
        await AssertNoPage(fixture);
    }

    [Test, Parallelizable]
    public async Task SetPageNode_AnotherNode_ReplacesThePage() {
        (JwtAuthFixture fixture, _, string admin) = await Start();
        using (fixture) {
            long first = await CreateNode(fixture, admin, "first", "first page");
            long second = await CreateNode(fixture, admin, "second", "second page");
            await ChooseAccepted(fixture, admin, first);
            await AssertServes(fixture, "first page");

            await ChooseAccepted(fixture, admin, second);

            await AssertServes(fixture, "second page");
        }
    }

    [TestCase(NodeAccess.Write), TestCase(NodeAccess.OrgWrite), Parallelizable]
    public async Task SetPageNode_NodeWritableByOthers_RefusesWithReason(NodeAccess opened) {
        (JwtAuthFixture fixture, _, string admin) = await Start();
        using (fixture) {
            long trusted = await CreateNode(fixture, admin, "trusted", "trusted page");
            long open = await CreateNode(fixture, admin, "open", "open page", NodeAccess.Read | opened);
            await ChooseAccepted(fixture, admin, trusted);

            using HttpResponseMessage refused = await Choose(fixture, admin, open);

            string body = await refused.Content.ReadAsStringAsync();
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), body);
            Assert.That(Json.Read<ErrorResponse>(body).Text, Is.EqualTo(
                $"Node '{open}' is writable by everybody or the organization. The onboarding page may only be writable by its owner and admins."));
            await AssertServes(fixture, "trusted page");
        }
    }

    [Test, Parallelizable]
    public async Task SetPageNode_UnknownNode_Returns404() {
        (JwtAuthFixture fixture, _, string admin) = await Start();
        using (fixture) {
            using HttpResponseMessage refused = await Choose(fixture, admin, 4711);

            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), await refused.Content.ReadAsStringAsync());
            await AssertNoPage(fixture);
        }
    }

    [TestCase(false, HttpStatusCode.Unauthorized), TestCase(true, HttpStatusCode.Forbidden), Parallelizable]
    public async Task SetPageNode_CallerNotAdmin_IsRefused(bool loggedIn, HttpStatusCode expected) {
        (JwtAuthFixture fixture, _, string admin) = await Start();
        using (fixture) {
            long nodeId = await CreateNode(fixture, admin, "page", "not chosen");
            string? caller = loggedIn ? await CreateCaller(fixture, "read", "write") : null;

            using HttpResponseMessage refused = await Choose(fixture, caller, nodeId);

            Assert.That(refused.StatusCode, Is.EqualTo(expected), await refused.Content.ReadAsStringAsync());
            await AssertNoPage(fixture);
        }
    }
}
