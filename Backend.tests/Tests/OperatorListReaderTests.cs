using Backend.Init;
using Backend.Models.Nodes;
using Backend.Models.Users;
using Backend.Services.NodeChanges;
using Backend.Services.OperatorLists;
using Backend.Services.Transactions;
using Backend.Services.Users;
using Backend.tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Info;

namespace Backend.tests.Tests;

/// <summary>Tests of <see cref="IOperatorListReader.ReadAsync"/>.</summary>
[TestFixture, Parallelizable]
public class OperatorListReaderTests {
    [Test, Parallelizable]
    [Description("A missing list, a list which cannot be used and a list without lines are three different answers.")]
    [TestCase("none", OperatorListState.Absent)]
    [TestCase("never-written", OperatorListState.Absent)]
    [TestCase("other-type", OperatorListState.Absent)]
    [TestCase("two", OperatorListState.Unusable)]
    [TestCase("not-text", OperatorListState.Unusable)]
    [TestCase("too-large", OperatorListState.Unusable)]
    [TestCase("empty", OperatorListState.Present)]
    [TestCase("blank-lines", OperatorListState.Present)]
    public async Task ReadAsync_AbsentUnusableAndEmpty_AreDistinct(string scenario, OperatorListState expected) {
        using DatabaseFixture fixture = new();
        long administrator = await AddAdministrator(fixture.EntityManager);
        byte[]? content = scenario switch {
            "never-written" => null,
            "empty" => [],
            "blank-lines" => " \r\n\t\n"u8.ToArray(),
            "too-large" => new byte[8 * 1024 + 1],
            _ => "entry"u8.ToArray()
        };
        if (scenario != "none")
            await AddList(fixture.EntityManager, scenario == "other-type" ? "other-list" : "a-list", administrator, content,
                scenario == "not-text" ? "application/octet-stream" : "text/markdown");
        if (scenario == "two")
            await AddList(fixture.EntityManager, "a-list", administrator, "entry"u8.ToArray());

        (OperatorListState State, string[] Lines) list = await Reader(fixture.EntityManager).ReadAsync("a-list");

        Assert.That(list.State, Is.EqualTo(expected));
        Assert.That(list.Lines, Is.Empty);
    }

    [Test, Parallelizable]
    [Description("The lines of the trusted list arrive without surrounding blanks, up to the size limit.")]
    public async Task ReadAsync_ListAtSizeLimit_ReturnsTrimmedLines() {
        using DatabaseFixture fixture = new();
        long administrator = await AddAdministrator(fixture.EntityManager);
        string head = " first\t\r\n\nsecond note\n";
        string filler = new('x', 8 * 1024 - head.Length);
        await AddList(fixture.EntityManager, "a-list", administrator, System.Text.Encoding.UTF8.GetBytes(head + filler));

        (OperatorListState State, string[] Lines) list = await Reader(fixture.EntityManager).ReadAsync("a-list");

        Assert.That(list.State, Is.EqualTo(OperatorListState.Present));
        Assert.That(list.Lines, Is.EqualTo(new[] { "first", "second note", filler }));
    }

    [Test, Parallelizable]
    [Description("A list the caller has not committed yet is read through the transaction of the caller.")]
    public async Task ReadAsync_InCallersTransaction_SeesUncommittedList() {
        string connection = new SqliteConnectionStringBuilder {
            DataSource = TestRunDirectory.DatabasePath("operator-list-" + Guid.NewGuid().ToString("N"))
        }.ConnectionString;
        IEntityManager database = new EntityManager(ClientFactory.Create(() => new SqliteConnection(connection), new SQLiteInfo(), false, true));
        await new DatabaseModelService(database, NullLogger<DatabaseModelService>.Instance, [], new ConfigurationBuilder().Build())
            .StartAsync(CancellationToken.None);
        using Transaction transaction = database.Transaction();
        long administrator = await AddAdministrator(database, transaction);
        await AddList(database, "a-list", administrator, "entry"u8.ToArray(), transaction: transaction);
        Assert.That((await Reader(database).ReadAsync("a-list")).State, Is.EqualTo(OperatorListState.Absent));

        (OperatorListState State, string[] Lines) list = await Reader(database).ReadAsync("a-list", transaction);

        Assert.That(list.Lines, Is.EqualTo(new[] { "entry" }));
    }

    static IOperatorListReader Reader(IEntityManager database) =>
        new OperatorListReader(database, new UserService(database, new UnitOfWorkRunner(database, new NodeChangeFeed(), [])));

    static Task<long> AddAdministrator(IEntityManager database, Transaction? transaction = null) => database.Insert<User>()
        .Columns(u => u.Name, u => u.Enabled, u => u.Permissions, u => u.CreatedAt)
        .Values("operator", true, "[\"admin\"]", DateTime.UtcNow).ReturnID().ExecuteAsync(transaction);

    static async Task AddList(IEntityManager database, string type, long ownerId, byte[]? content, string contentType = "text/markdown",
        Transaction? transaction = null) {
        long? typeId = await database.Load<NodeType>(t => t.Id).Where(t => t.Type == type).ExecuteScalarAsync<long?>(transaction);
        typeId ??= await database.Insert<NodeType>().Columns(t => t.Type).Values(type).ReturnID().ExecuteAsync(transaction);
        await database.Insert<Node>()
            .Columns(n => n.TypeId, n => n.Name, n => n.OwnerId, n => n.Access, n => n.ContentType, n => n.Content)
            .Values(typeId.Value, "list", ownerId, NodeAccess.Read, contentType, content)
            .ExecuteAsync(transaction);
    }
}
