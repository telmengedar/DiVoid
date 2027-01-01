#nullable enable
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Backend.Errors.Exceptions;
using Backend.Models.Messages;
using Backend.Models.Nodes;
using Backend.Services.Messages;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.AspNetCore.Services.Patches;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>Checks what a write answers which the database refuses, and that a failed write leaves nothing behind.</summary>
[TestFixture, Parallelizable]
public class WriteConflictHttpTests {
    static string Url(params string[] path) => Rest.Path(new[] { TestSetup.BaseUrl, "api" }.Concat(path).ToArray());

    static HttpRequestMessage Request(NodeChangeFeedFixture graph, string url, HttpContent content) {
        HttpRequestMessage request = new(HttpMethod.Post, url) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", graph.Key.PlaintextKey);
        return request;
    }

    static void FailResultRead(NodeChangeFeedFixture graph, string table, Exception failure) =>
        graph.Probe.BeforeRead = sql => sql.Contains(table, StringComparison.OrdinalIgnoreCase) ? Task.FromException(failure) : Task.CompletedTask;

    static Task<long> NodeCount(NodeChangeFeedFixture graph) =>
        graph.Database.Load<Node>(DB.Count()).ExecuteScalarAsync<long>();

    [Test, Parallelizable]
    [Description("A content upload which stays in conflict answers 503 database_busy and keeps the old content")]
    public async Task UploadContent_ConflictExhausted_AnswersDatabaseBusy() {
        using NodeChangeFeedFixture graph = await NodeChangeFeedFixture.CreateAsync(postgres: true);
        await graph.Database.DBClient.NonQueryAsync("""
            CREATE FUNCTION refuse_content() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN
            RAISE EXCEPTION USING ERRCODE = '40001', MESSAGE = 'injected conflict'; END $$
            """);
        await graph.Database.DBClient.NonQueryAsync("CREATE CONSTRAINT TRIGGER refuse_content AFTER UPDATE ON node DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (OLD.content IS DISTINCT FROM NEW.content) EXECUTE FUNCTION refuse_content()");
        using HttpClient client = graph.Host.CreateClient();
        using HttpRequestMessage request = Request(graph, Url("nodes", graph.RootId.ToString(), "content"), new StringContent("refused", Encoding.UTF8, "text/plain"));

        using HttpResponseMessage response = await client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        ErrorResponse error = Json.Read<ErrorResponse>(await response.Content.ReadAsStringAsync());
        Assert.That(error.Code, Is.EqualTo("database_busy"));
        Assert.That(error.Text, Is.EqualTo("The database aborted the write. Nothing was written and the request can be repeated."));
        Assert.That(graph.PostgresScalar<bool>("SELECT content IS NULL FROM node WHERE id = @id", ("id", graph.RootId)), Is.True);
    }

    [Test, Parallelizable]
    [Description("The log entry of a refused write carries the failure of the database")]
    public async Task HandleError_Conflict_LogsCause() {
        LogCapture logs = new();
        using NodeChangeFeedFixture graph = await NodeChangeFeedFixture.CreateAsync(configureServices: services => services.AddSingleton<ILoggerProvider>(logs));
        FailResultRead(graph, "JOIN nodetype", new PostgresException("conflict", "ERROR", "ERROR", PostgresErrorCodes.OutOfMemory));
        using HttpClient client = graph.Host.CreateClient();
        using HttpRequestMessage request = Request(graph, Url("nodes"), new StringContent("""{"name":"refused"}""", Encoding.UTF8, "application/json"));

        using HttpResponseMessage response = await client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        (LogLevel Level, Exception? Exception, IReadOnlyDictionary<string, object?> Fields) entry = logs.Entries.Single(logged => logged.Exception is DatabaseBusyException);
        Assert.That(entry.Level, Is.EqualTo(LogLevel.Error));
        Assert.That((entry.Exception!.InnerException as PostgresException)?.SqlState, Is.EqualTo(PostgresErrorCodes.OutOfMemory));
    }

    [Test, Parallelizable]
    [Description("A node create whose result can not be read creates nothing")]
    public async Task CreateNode_ResultReadFails_NothingWritten() {
        using NodeChangeFeedFixture graph = await NodeChangeFeedFixture.CreateAsync();
        long before = await NodeCount(graph);
        FailResultRead(graph, "JOIN nodetype", new IOException("result read failed"));

        Assert.ThrowsAsync<IOException>(() => graph.Nodes.CreateNode(new NodeDetails { Name = "unread" }, graph.OwnerId));

        Assert.That(await NodeCount(graph), Is.EqualTo(before));
    }

    [Test, Parallelizable]
    [Description("A node patch whose result can not be read changes nothing")]
    public async Task Patch_ResultReadFails_NothingWritten() {
        using NodeChangeFeedFixture graph = await NodeChangeFeedFixture.CreateAsync();
        long id = (await graph.Nodes.CreateNode(new NodeDetails { Name = "counted", Severity = 1 }, graph.OwnerId)).Id!.Value;
        FailResultRead(graph, "JOIN nodetype", new IOException("result read failed"));

        Assert.ThrowsAsync<IOException>(() => graph.Nodes.Patch(id, [new PatchOperation { Op = "add", Path = "/severity", Value = 1 }], graph.OwnerId, false, default));

        graph.Probe.BeforeRead = null;
        Assert.That((await graph.Nodes.GetNodeById(id, graph.OwnerId, false)).Severity, Is.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("A node patch answers with the values it has written")]
    public async Task Patch_Response_HoldsWrittenValues() {
        using NodeChangeFeedFixture graph = await NodeChangeFeedFixture.CreateAsync();
        long id = (await graph.Nodes.CreateNode(new NodeDetails { Name = "before" }, graph.OwnerId)).Id!.Value;

        NodeDetails answer = await graph.Nodes.Patch(id, [new PatchOperation { Op = "replace", Path = "/name", Value = "after" }], graph.OwnerId, false, default);

        Assert.That(answer.Name, Is.EqualTo("after"));
    }

    [Test, Parallelizable]
    [Description("A content edit whose result can not be read leaves the content as it was")]
    public async Task PatchContent_ResultReadFails_NothingWritten() {
        using NodeChangeFeedFixture graph = await NodeChangeFeedFixture.CreateAsync();
        long id = (await graph.Nodes.CreateNode(new NodeDetails { Name = "edited" }, graph.OwnerId)).Id!.Value;
        using MemoryStream initial = new("seed"u8.ToArray());
        await graph.Nodes.UploadContent(id, "text/plain", initial, graph.OwnerId, false);
        FailResultRead(graph, "JOIN nodetype", new IOException("result read failed"));

        Assert.ThrowsAsync<IOException>(() => graph.Nodes.PatchContent(id,
            [new ContentEdit { Unit = ContentEditUnit.Char, Start = 0, Length = 0, Value = "a" }], graph.OwnerId, false, default));

        graph.Probe.BeforeRead = null;
        (_, Stream content) = await graph.Nodes.GetNodeData(id, graph.OwnerId, false);
        using StreamReader stored = new(content);
        Assert.That(await stored.ReadToEndAsync(), Is.EqualTo("seed"));
    }

    [Test, Parallelizable]
    [Description("A message whose result can not be read is not sent")]
    public async Task Create_ResultReadFails_NothingWritten() {
        using NodeChangeFeedFixture graph = await NodeChangeFeedFixture.CreateAsync();
        IMessageService messages = graph.Host.Services.GetRequiredService<IMessageService>();
        long before = await graph.Database.Load<Message>(DB.Count()).ExecuteScalarAsync<long>();
        FailResultRead(graph, "FROM message", new IOException("result read failed"));

        Assert.ThrowsAsync<IOException>(() => messages.Create(graph.OwnerId, new MessageDetails { RecipientId = graph.OwnerId, Subject = "unread", Body = "body" }));

        graph.Probe.BeforeRead = null;
        Assert.That(await graph.Database.Load<Message>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(before));
    }
}
