using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Backend.Models.Nodes;
using Backend.Services.ChangeStreams;
using Backend.Services.Embeddings;
using Backend.Services.Nodes;
using Backend.Services.Transactions;
using Backend.tests.Fixtures;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;
using NUnit.Framework;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.AspNetCore.Services.Formatters.DataStream;
using Pooshit.AspNetCore.Services.Patches;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Info;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>
/// pins on a real database how the Postgres function producer embeds the windows of a write and the phrasings of a search at the same time
/// </summary>
[TestFixture, Parallelizable, Category("PostgresParallelWindows")]
public class ParallelWindowsPostgresTests {
    const string Refused = "refused by the model provider";

    const string CountingStub = """
        CREATE SEQUENCE embedding_requests;
        CREATE TABLE embedding_call (started timestamptz, finished timestamptz);
        CREATE OR REPLACE FUNCTION embedding(model_id text, content text) RETURNS real[] LANGUAGE plpgsql AS
        $$
        DECLARE began timestamptz := clock_timestamp();
        BEGIN
            PERFORM nextval('embedding_requests');
            IF position('REFUSE' in content) > 0 THEN
                RAISE EXCEPTION 'refused by the model provider';
            END IF;
            PERFORM pg_advisory_xact_lock_shared(1);
            PERFORM pg_sleep(0.2);
            INSERT INTO embedding_call VALUES (began, clock_timestamp());
            IF position('NOTHING' in content) > 0 THEN
                RETURN NULL;
            END IF;
            RETURN (SELECT array_agg(sin(i)::real) FROM generate_series(1, 3072) i);
        END $$
        """;

    const string HighestOverlap = "SELECT max((SELECT count(*) FROM embedding_call b WHERE b.started <= a.started AND b.finished > a.started)) FROM embedding_call a";

    const string Requests = "SELECT CASE WHEN is_called THEN last_value ELSE 0 END FROM embedding_requests";

    const string Waiting = "SELECT count(*) FROM pg_locks l JOIN pg_database d ON d.oid = l.database WHERE d.datname = current_database() AND l.locktype = 'advisory' AND NOT l.granted";

    static async Task<EmbeddingPostgresDatabase> CreateDatabase(bool counting) {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("POSTGRES_CONNECTION")))
            Assert.Ignore("POSTGRES_CONNECTION is required");
        EmbeddingPostgresDatabase database = new();
        await database.Start();
        if (counting)
            database.Scalar<object>(CountingStub + "; SELECT 1");
        return database;
    }

    static PostgresFunctionEmbeddingProducer Producer(string connectionString) =>
        new(connectionString, NullLogger<PostgresFunctionEmbeddingProducer>.Instance);

    static NodeService Service(EmbeddingPostgresDatabase database, IEmbeddingProducer producer) =>
        Service(database.Entities, producer);

    static NodeService Service(IEntityManager entities, IEmbeddingProducer producer) =>
        new(entities, new EmbeddingCapability(true, producer), new UnitOfWorkRunner(entities, new ChangeHub(), []));

    static IEntityManager Entities(string connectionString) =>
        new EntityManager(ClientFactory.Create(() => new NpgsqlConnection(connectionString), new PostgreInfo(), true));

    static byte[] Text(int length, string start = "") =>
        Encoding.UTF8.GetBytes((start + string.Concat(Enumerable.Range(0, length / 3).Select(i => $"w{i} ")))[..length]);

    static string[] Windows(int count) => Enumerable.Range(0, count).Select(i => $"window {i}").ToArray();

    static string[] Phrasings(int count) => Enumerable.Range(0, count).Select(i => $"phrasing {i}").ToArray();

    static async Task<string> Search(NodeService service, string[] phrasings, string? path = null) {
        NodePathFilter filter = new() { Path = path, Queries = phrasings, Fields = ["id", "similarity"] };
        AsyncPageResponseWriter<NodeDetails> page = path == null
            ? await service.ListPaged(filter, callerId: 0, isAdmin: true)
            : await service.ListPagedByPath(filter, callerId: 0, isAdmin: true, CancellationToken.None);
        using MemoryStream stream = new();
        await page.Write(stream);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    static async Task CreateRankedNodes(NodeService service) {
        for (int i = 0; i < 12; i++)
            await service.CreateNode(new NodeDetails { Type = "documentation", Name = $"ranked {i}" }, callerId: 0);
    }

    static bool ComputedByStatement(ISqlToken[] expressions) =>
        expressions.All(expression => ExpressionPreparer.Prepare(expression).CommandText.Contains("embedding ( @"));

    static async Task UntilClosed(EmbeddingPostgresDatabase database, string application) {
        string open = $"SELECT count(*) FROM pg_stat_activity WHERE application_name = '{application}'";
        for (int i = 0; i < 100 && database.Scalar<long>(open) > 0; i++)
            await Task.Delay(50);
        Assert.That(database.Scalar<long>(open), Is.Zero);
    }

    static async Task<long> CreateNode(NodeService service) =>
        (await service.CreateNode(new NodeDetails { Type = "documentation", Name = "parallel" }, callerId: 0)).Id!.Value;

    static Task Upload(NodeService service, long id, byte[] body, CancellationToken ct = default) =>
        service.UploadContent(id, "text/markdown", new MemoryStream(body), callerId: 0, isAdmin: true, ct);

    static string Stored(EmbeddingPostgresDatabase database, long id) =>
        database.Scalar<string>("SELECT embedding::text || '|' || encode(coalesce(content, ''), 'hex') FROM node WHERE id = @id", ("id", id));

    static NpgsqlConnection Block(EmbeddingPostgresDatabase database) {
        NpgsqlConnection connection = new(database.ConnectionString + ";Pooling=false");
        connection.Open();
        using NpgsqlCommand command = new("SELECT pg_advisory_lock(1)", connection);
        command.ExecuteNonQuery();
        return connection;
    }

    static async Task UntilWaiting(EmbeddingPostgresDatabase database, long calls) {
        for (int i = 0; i < 200 && database.Scalar<long>(Waiting) < calls; i++)
            await Task.Delay(50);
        Assert.That(database.Scalar<long>(Waiting), Is.EqualTo(calls), "calls waiting inside the embedding function");
    }

    [TestCase(2000, 1), Parallelizable]
    [TestCase(20000, 5)]
    [TestCase(112000, 31)]
    [TestCase(272000, 32)]
    [Description("Short, long and capped nodes store bit for bit the vector which one statement embedding all windows in turn stores.")]
    public async Task EmbedWindowsAheadAsync_WrittenNode_StoresSameVectorAsSingleStatement(int length, int windows) {
        using EmbeddingPostgresDatabase database = await CreateDatabase(counting: false);
        NodeService parallel = Service(database, Producer(database.ConnectionString));
        NodeService inTurn = Service(database, new StubFunctionEmbeddingProducer());
        byte[] body = Text(length);
        Assert.That(EmbeddingInputComposer.ComposeWindows("parallel", body, "text/markdown"), Has.Length.EqualTo(windows));
        long first = await CreateNode(parallel);
        long second = await CreateNode(inTurn);

        await Upload(parallel, first, body);
        await Upload(inTurn, second, body);

        Assert.That(Stored(database, first), Is.EqualTo(Stored(database, second)));
    }

    [Test, Parallelizable]
    [Description("A long write asks for eight windows at the same time and for every window once.")]
    public async Task EmbedWindowsAheadAsync_LongNode_RunsBoundedCallsAtTheSameTime() {
        using EmbeddingPostgresDatabase database = await CreateDatabase(counting: true);
        NodeService service = Service(database, Producer(database.ConnectionString));
        long id = await CreateNode(service);
        database.Scalar<object>("TRUNCATE embedding_call; ALTER SEQUENCE embedding_requests RESTART; SELECT 1");

        await Upload(service, id, Text(112000));

        Assert.Multiple(() => {
            Assert.That(database.Scalar<long>(Requests), Is.EqualTo(31));
            Assert.That(database.Scalar<long>(HighestOverlap), Is.EqualTo(PostgresFunctionEmbeddingProducer.MaxCallsPerRequest));
        });
    }

    [Test, Parallelizable]
    [Description("A refused window fails the write, keeps text and vector as they were and asks for no further windows.")]
    public async Task EmbedWindowsAheadAsync_RefusedWindow_SavesNothing() {
        using EmbeddingPostgresDatabase database = await CreateDatabase(counting: true);
        NodeService service = Service(database, Producer(database.ConnectionString));
        long id = await CreateNode(service);
        await Upload(service, id, Text(20000));
        string before = Stored(database, id);
        database.Scalar<object>("ALTER SEQUENCE embedding_requests RESTART; SELECT 1");

        Exception failure = Assert.CatchAsync(() => Upload(service, id, Text(112000, "REFUSE ")))!;

        Assert.Multiple(() => {
            Assert.That(failure.ToString(), Does.Contain(Refused));
            Assert.That(database.Scalar<long>(Requests), Is.InRange(1, 30));
            Assert.That(Stored(database, id), Is.EqualTo(before));
        });
    }

    [Test, Parallelizable]
    [Description("A write for one of whose windows the model answers NULL saves the content without a vector, as the single statement does.")]
    public async Task EmbedWindowsAheadAsync_NullForOneWindow_StoresSameAsSingleStatement() {
        using EmbeddingPostgresDatabase database = await CreateDatabase(counting: true);
        NodeService parallel = Service(database, Producer(database.ConnectionString));
        NodeService inTurn = Service(database, new StubFunctionEmbeddingProducer());
        byte[] body = Text(20000, "NOTHING ");
        Assert.That(EmbeddingInputComposer.ComposeWindows("parallel", body, "text/markdown").Count(window => window.Contains("NOTHING")), Is.EqualTo(1));
        long first = await CreateNode(parallel);
        long second = await CreateNode(inTurn);
        await Upload(inTurn, second, body);
        database.Scalar<object>("TRUNCATE embedding_call; SELECT 1");

        await Upload(parallel, first, body);

        Assert.Multiple(() => {
            Assert.That(database.Scalar<long>(HighestOverlap), Is.GreaterThan(1), "the windows were computed ahead");
            Assert.That(database.Scalar<bool>("SELECT embedding IS NULL FROM node WHERE id = @id", ("id", first)), Is.True);
            Assert.That(database.Scalar<bool>("SELECT embedding IS NULL FROM node WHERE id = @id", ("id", second)), Is.True);
            Assert.That(database.Scalar<byte[]>("SELECT content FROM node WHERE id = @id", ("id", first)), Is.EqualTo(body));
        });
    }

    [Test, Parallelizable]
    [Description("A write cancelled while windows are embedded saves nothing and can be repeated.")]
    public async Task EmbedWindowsAheadAsync_CancelledWhileEmbedding_SavesNothing() {
        using EmbeddingPostgresDatabase database = await CreateDatabase(counting: true);
        NodeService service = Service(database, Producer(database.ConnectionString));
        long id = await CreateNode(service);
        string before = Stored(database, id);
        database.Scalar<object>("ALTER SEQUENCE embedding_requests RESTART; SELECT 1");
        using CancellationTokenSource source = new();
        using NpgsqlConnection blocker = Block(database);
        Task upload = Upload(service, id, Text(112000), source.Token);
        await UntilWaiting(database, PostgresFunctionEmbeddingProducer.MaxCallsPerRequest);

        source.Cancel();

        Assert.CatchAsync<OperationCanceledException>(() => upload.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Multiple(() => {
            Assert.That(database.Scalar<long>(Requests), Is.EqualTo(PostgresFunctionEmbeddingProducer.MaxCallsPerRequest));
            Assert.That(Stored(database, id), Is.EqualTo(before));
        });
        blocker.Close();
        await Upload(service, id, Text(112000));
        Assert.That(Stored(database, id), Is.Not.EqualTo(before));
    }

    [Test, Parallelizable]
    [Description("No more than 8 windows of all writes are computed ahead at the same time; a further write embeds in its own statement, and a single free connection is handed back.")]
    public async Task EmbedWindowsAheadAsync_ConnectionsInUse_EmbedsInTheWriteStatement() {
        using EmbeddingPostgresDatabase database = await CreateDatabase(counting: true);
        PostgresFunctionEmbeddingProducer producer = Producer(database.ConnectionString);
        using (NpgsqlConnection blocker = Block(database)) {
            Task<ISqlToken[]> running = producer.EmbedWindowsAheadAsync(Windows(7), CancellationToken.None);
            await UntilWaiting(database, 7);

            ISqlToken[] further = await producer.EmbedWindowsAheadAsync(Windows(8), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

            Assert.That(further, Is.Empty);
            Assert.That(database.Scalar<long>(Requests), Is.EqualTo(7));
            blocker.Close();
            await running;
        }

        using (NpgsqlConnection blocker = Block(database)) {
            Task<ISqlToken[]> running = producer.EmbedWindowsAheadAsync(Windows(9), CancellationToken.None);
            await UntilWaiting(database, 8);

            ISqlToken[] further = await producer.EmbedWindowsAheadAsync(Windows(8), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

            Assert.That(further, Is.Empty);
            blocker.Close();
            await running;
        }
    }

    [TestCase("window"), Parallelizable]
    [TestCase("REFUSE")]
    [Description("The extra connections are closed when the windows are done, whether the model answered or refused.")]
    public async Task EmbedWindowsAheadAsync_WindowsDone_ClosesExtraConnections(string window) {
        using EmbeddingPostgresDatabase database = await CreateDatabase(counting: true);
        string application = "windows-" + Guid.NewGuid().ToString("N");
        PostgresFunctionEmbeddingProducer producer = Producer(new NpgsqlConnectionStringBuilder(database.ConnectionString) { ApplicationName = application }.ConnectionString);

        Exception? failure = null;
        try {
            await producer.EmbedWindowsAheadAsync(Enumerable.Repeat(window, 8).ToArray(), CancellationToken.None);
        }
        catch (Exception exception) {
            failure = exception;
        }

        Assert.That(database.Scalar<long>(Requests), Is.GreaterThan(0), "the windows were computed ahead");
        Assert.That(failure != null, Is.EqualTo(window == "REFUSE"));
        await UntilClosed(database, application);
    }

    [Test, Parallelizable]
    [Description("Windows the model refused hand their connections back, so later writes are computed at the same time again.")]
    public async Task EmbedWindowsAheadAsync_AfterRefusedWindows_RunsBoundedCallsAtTheSameTime() {
        using EmbeddingPostgresDatabase database = await CreateDatabase(counting: true);
        PostgresFunctionEmbeddingProducer producer = Producer(database.ConnectionString);
        string[] refused = Enumerable.Repeat("REFUSE", 8).ToArray();
        for (int i = 0; i < 5; i++)
            Assert.That(Assert.CatchAsync(() => producer.EmbedWindowsAheadAsync(refused, CancellationToken.None))!.ToString(), Does.Contain(Refused));

        ISqlToken[] vectors = await producer.EmbedWindowsAheadAsync(Windows(8), CancellationToken.None);

        Assert.Multiple(() => {
            Assert.That(vectors, Has.Length.EqualTo(8));
            Assert.That(database.Scalar<long>(HighestOverlap), Is.EqualTo(8));
        });
    }

    [TestCase(1), Parallelizable]
    [TestCase(4)]
    [Description("A server which refuses further connections does not fail a write which has its own: upload, rename and backfill store the vector of the single statement.")]
    public async Task EmbedWindowsAheadAsync_ServerRefusesConnections_WritesStillStoreTheVector(int limit) {
        using EmbeddingPostgresDatabase database = await CreateDatabase(counting: false);
        NodeService inTurn = Service(database, new StubFunctionEmbeddingProducer());
        byte[] body = Text(112000);
        long id = await CreateNode(inTurn);
        long expected = await CreateNode(inTurn);
        await Upload(inTurn, expected, body);
        string role = "windows_" + Guid.NewGuid().ToString("N");
        database.Scalar<object>($"CREATE ROLE {role} LOGIN PASSWORD 'limited' CONNECTION LIMIT {limit}; GRANT ALL ON ALL TABLES IN SCHEMA public TO {role}; GRANT ALL ON ALL SEQUENCES IN SCHEMA public TO {role}; SELECT 1");
        string connection = new NpgsqlConnectionStringBuilder(database.ConnectionString) { Username = role, Password = "limited" }.ConnectionString;
        try {
            IEntityManager entities = Entities(connection);
            PostgresFunctionEmbeddingProducer producer = Producer(connection);
            NodeService limited = Service(entities, producer);

            await Upload(limited, id, body);
            string uploaded = Stored(database, id);
            await limited.Patch(id, [new PatchOperation { Op = "replace", Path = "/name", Value = "renamed" }], callerId: 0, isAdmin: true, CancellationToken.None);
            await limited.Patch(id, [new PatchOperation { Op = "replace", Path = "/name", Value = "parallel" }], callerId: 0, isAdmin: true, CancellationToken.None);
            string renamed = Stored(database, id);
            database.Scalar<object>($"UPDATE node SET embedding = NULL WHERE id = {id}; SELECT 1");
            await new EmbeddingBackfillService(entities, new EmbeddingCapability(true, producer), new Mock<IEmbeddingModelGuard>().Object, NullLogger<EmbeddingBackfillService>.Instance).RunAsync([id]);

            Assert.Multiple(() => {
                Assert.That(uploaded, Is.EqualTo(Stored(database, expected)), "upload");
                Assert.That(renamed, Is.EqualTo(Stored(database, expected)), "rename");
                Assert.That(Stored(database, id), Is.EqualTo(Stored(database, expected)), "backfill");
            });
        }
        finally {
            NpgsqlConnection.ClearAllPools();
            database.Scalar<object>($"DROP OWNED BY {role}; DROP ROLE {role}; SELECT 1");
        }
    }

    [Test, Parallelizable]
    [Description("A write holding the only connection of the request pool still computes its windows at the same time, without waiting for that pool.")]
    public async Task EmbedWindowsAheadAsync_RequestPoolExhausted_RunsBoundedCallsAtTheSameTime() {
        using EmbeddingPostgresDatabase database = await CreateDatabase(counting: true);
        string connection = new NpgsqlConnectionStringBuilder(database.ConnectionString) { MaxPoolSize = 1, Timeout = 3 }.ConnectionString;
        NodeService service = Service(Entities(connection), Producer(connection));
        long id = await CreateNode(service);
        database.Scalar<object>("TRUNCATE embedding_call; SELECT 1");

        await Upload(service, id, Text(112000));

        Assert.That(database.Scalar<long>(HighestOverlap), Is.EqualTo(8));
    }

    [TestCase(2, null), Parallelizable]
    [TestCase(3, null)]
    [TestCase(10, null)]
    [TestCase(3, "[type:documentation]")]
    [Description("A search whose phrasings are embedded at the same time returns the rows, order and similarity values of the single statement, in list and path mode.")]
    public async Task EmbedManyAsync_Search_ReturnsSameResultAsSingleStatement(int count, string? path) {
        using EmbeddingPostgresDatabase database = await CreateDatabase(counting: false);
        PostgresFunctionEmbeddingProducer producer = Producer(database.ConnectionString);
        NodeService parallel = Service(database, producer);
        NodeService inStatement = Service(database, new StubFunctionEmbeddingProducer());
        await CreateRankedNodes(inStatement);
        Assert.That(ComputedByStatement(await producer.EmbedManyAsync(Phrasings(count), EmbeddingPurpose.Query, CancellationToken.None)), Is.False);

        string expected = await Search(inStatement, Phrasings(count), path);

        Assert.That(expected, Does.Contain("similarity"));
        Assert.That(await Search(parallel, Phrasings(count), path), Is.EqualTo(expected));
    }

    [TestCase(3, 1), Parallelizable]
    [TestCase(2, 2)]
    [Description("A search whose phrasings the model answers partly or only with NULL returns the result of the single statement.")]
    public async Task EmbedManyAsync_NullFromModel_ReturnsSameResultAsSingleStatement(int count, int unanswered) {
        using EmbeddingPostgresDatabase database = await CreateDatabase(counting: true);
        PostgresFunctionEmbeddingProducer producer = Producer(database.ConnectionString);
        NodeService parallel = Service(database, producer);
        NodeService inStatement = Service(database, new StubFunctionEmbeddingProducer());
        await CreateRankedNodes(inStatement);
        string[] phrasings = [.. Phrasings(count - unanswered), .. Enumerable.Repeat("NOTHING", unanswered)];
        Assert.That(ComputedByStatement(await producer.EmbedManyAsync(phrasings, EmbeddingPurpose.Query, CancellationToken.None)), Is.False);

        string expected = await Search(inStatement, phrasings);

        Assert.That(expected, Does.Contain("similarity"));
        Assert.That(await Search(parallel, phrasings), Is.EqualTo(expected));
    }

    [TestCase(3, 3), Parallelizable]
    [TestCase(10, 8)]
    [Description("A search asks for its phrasings at the same time, up to the bound, and for every phrasing once.")]
    public async Task EmbedManyAsync_Search_RunsBoundedCallsAtTheSameTime(int count, int overlap) {
        using EmbeddingPostgresDatabase database = await CreateDatabase(counting: true);
        NodeService service = Service(database, Producer(database.ConnectionString));
        await CreateRankedNodes(Service(database, new StubFunctionEmbeddingProducer()));
        database.Scalar<object>("TRUNCATE embedding_call; ALTER SEQUENCE embedding_requests RESTART; SELECT 1");

        await Search(service, Phrasings(count));

        Assert.Multiple(() => {
            Assert.That(database.Scalar<long>(Requests), Is.EqualTo(count));
            Assert.That(database.Scalar<long>(HighestOverlap), Is.EqualTo(overlap));
        });
    }

    [Test, Parallelizable]
    [Description("Searches and writes share the bound: while a search holds all connections a write and a further search embed in their statements.")]
    public async Task EmbedManyAsync_ConnectionsHeldBySearch_LeavesOthersToTheirStatements() {
        using EmbeddingPostgresDatabase database = await CreateDatabase(counting: true);
        PostgresFunctionEmbeddingProducer producer = Producer(database.ConnectionString);
        using NpgsqlConnection blocker = Block(database);
        Task<ISqlToken[]> running = producer.EmbedManyAsync(Phrasings(10), EmbeddingPurpose.Query, CancellationToken.None);
        await UntilWaiting(database, PostgresFunctionEmbeddingProducer.MaxParallelConnections);

        ISqlToken[] write = await producer.EmbedWindowsAheadAsync(Windows(8), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        ISqlToken[] search = await producer.EmbedManyAsync(Phrasings(3), EmbeddingPurpose.Query, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Multiple(() => {
            Assert.That(write, Is.Empty);
            Assert.That(ComputedByStatement(search), Is.True);
            Assert.That(database.Scalar<long>(Requests), Is.EqualTo(8));
        });
        blocker.Close();
        await running;
    }

    [TestCase(1), Parallelizable]
    [TestCase(4)]
    [Description("A server which refuses further connections does not fail a search: it returns the result of the single statement.")]
    public async Task EmbedManyAsync_ServerRefusesConnections_SearchStillAnswers(int limit) {
        using EmbeddingPostgresDatabase database = await CreateDatabase(counting: false);
        NodeService inStatement = Service(database, new StubFunctionEmbeddingProducer());
        await CreateRankedNodes(inStatement);
        string role = "search_" + Guid.NewGuid().ToString("N");
        database.Scalar<object>($"CREATE ROLE {role} LOGIN PASSWORD 'limited' CONNECTION LIMIT {limit}; GRANT ALL ON ALL TABLES IN SCHEMA public TO {role}; SELECT 1");
        string connection = new NpgsqlConnectionStringBuilder(database.ConnectionString) { Username = role, Password = "limited" }.ConnectionString;
        try {
            NodeService limited = Service(Entities(connection), Producer(connection));

            string result = await Search(limited, Phrasings(6));

            Assert.That(result, Is.EqualTo(await Search(inStatement, Phrasings(6))));
        }
        finally {
            NpgsqlConnection.ClearAllPools();
            database.Scalar<object>($"DROP OWNED BY {role}; DROP ROLE {role}; SELECT 1");
        }
    }

    [Test, Parallelizable]
    [Description("A cancelled search ends its running calls, closes their connections and frees them for the next search while the model still does not answer.")]
    public async Task EmbedManyAsync_CancelledWhileEmbedding_ClosesExtraConnections() {
        using EmbeddingPostgresDatabase database = await CreateDatabase(counting: true);
        string application = "search-" + Guid.NewGuid().ToString("N");
        PostgresFunctionEmbeddingProducer producer = Producer(new NpgsqlConnectionStringBuilder(database.ConnectionString) { ApplicationName = application }.ConnectionString);
        using CancellationTokenSource source = new();
        using NpgsqlConnection blocker = Block(database);
        Task search = Service(database, producer).ListPaged(new NodeFilter { Queries = Phrasings(10) }, callerId: 0, isAdmin: true, source.Token);
        await UntilWaiting(database, PostgresFunctionEmbeddingProducer.MaxCallsPerRequest);

        source.Cancel();

        Assert.CatchAsync<OperationCanceledException>(() => search.WaitAsync(TimeSpan.FromSeconds(10)));
        await UntilClosed(database, application);
        Assert.That(database.Scalar<long>(Waiting), Is.Zero);
        Assert.That(database.Scalar<long>(Requests), Is.EqualTo(PostgresFunctionEmbeddingProducer.MaxCallsPerRequest));
        Task<ISqlToken[]> next = producer.EmbedManyAsync(Phrasings(8), EmbeddingPurpose.Query, CancellationToken.None);
        await UntilWaiting(database, PostgresFunctionEmbeddingProducer.MaxCallsPerRequest);
        blocker.Close();
        Assert.That(ComputedByStatement(await next), Is.False);
    }

    [Test, Parallelizable]
    [Description("A refused phrasing fails the search and ends the other running calls without waiting for the model.")]
    public async Task EmbedManyAsync_RefusedWhileOthersRun_EndsRunningCalls() {
        using EmbeddingPostgresDatabase database = await CreateDatabase(counting: true);
        string application = "refused-" + Guid.NewGuid().ToString("N");
        PostgresFunctionEmbeddingProducer producer = Producer(new NpgsqlConnectionStringBuilder(database.ConnectionString) { ApplicationName = application }.ConnectionString);
        using NpgsqlConnection blocker = Block(database);

        Exception failure = Assert.CatchAsync(() => producer.EmbedManyAsync([.. Phrasings(7), "REFUSE"], EmbeddingPurpose.Query, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)))!;

        Assert.That(failure.ToString(), Does.Contain(Refused));
        await UntilClosed(database, application);
        Assert.That(database.Scalar<long>(Waiting), Is.Zero);
    }

    [Test, Parallelizable]
    [Description("Text the database cannot store is still answered as a bad request when it is found while windows or phrasings are embedded.")]
    public async Task EmbedWindowsAheadAsync_NulInLongContent_AnswersBadRequest() {
        using EmbeddingPostgresDatabase database = await CreateDatabase(counting: false);
        NpgsqlConnectionStringBuilder connection = new(database.ConnectionString);
        using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory(
            configuration: new Dictionary<string, string?> {
                ["Database:Type"] = "Postgres",
                ["Database:Host"] = connection.Host,
                ["Database:Port"] = connection.Port.ToString(),
                ["Database:Instance"] = connection.Database,
                ["Database:User"] = connection.Username,
                ["Database:Password"] = connection.Password
            },
            configureServices: services => services.AddSingleton<IEmbeddingCapability>(new EmbeddingCapability(true, Producer(database.ConnectionString))));
        IHttpService http = TestSetup.HttpServiceFor(factory);
        long id = await CreateNode(Service(database, new StubFunctionEmbeddingProducer()));
        using HttpRequestMessage request = await http.CreateRequest(Rest.Path(TestSetup.BaseUrl, "api", "nodes", id, "content"), HttpMethod.Post, null);
        request.Content = new ByteArrayContent(Text(20000, "a\0b "));
        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("text/plain");

        using HttpResponseMessage response = await http.Send<HttpResponseMessage>(request, null);

        string body = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), body);
        Assert.That(Json.Read<ErrorResponse>(body).Text, Is.EqualTo("Text contains a NUL character (U+0000), which cannot be stored."));

        using HttpResponseMessage search = await http.Get<HttpResponseMessage>(Rest.PathQuery(new QueryParameters(new QueryParameter("queries", "a\0b"), new QueryParameter("queries", "other")), TestSetup.BaseUrl, "api", "nodes"));

        Assert.That(search.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), await search.Content.ReadAsStringAsync());
    }
}
