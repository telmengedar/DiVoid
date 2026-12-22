using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Backend.Models.Nodes;
using Backend.Services.Embeddings;
using Backend.Services.NodeChanges;
using Backend.Services.Nodes;
using Backend.Services.Transactions;
using Moq;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Info;

namespace Backend.tests.Tests;

/// <summary>
/// pins how the statement of a path query grows with its depth, captured at the <see cref="IDBClient.ReaderAsync"/> boundary
/// </summary>
[TestFixture, Parallelizable, Category("Unit")]
public class PathSqlGrowthTests
{
    const long CallerId = 424242;
    const int Depths = 10;

    static (string Sql, object[] Parameters) Capture(string dialect, string path, bool isAdmin)
    {
        string? sql = null;
        object[] parameters = [];
        NotSupportedException stop = new("captured");

        void Keep(string command, IEnumerable<object> values)
        {
            sql ??= command;
            parameters = values.ToArray();
        }

        Mock<IDBClient> client = new();
        client.SetupGet(c => c.DBInfo).Returns(dialect == "Postgres" ? new PostgreInfo() : new SQLiteInfo());
        client.Setup(c => c.ReaderAsync(It.IsAny<Transaction>(), It.IsAny<string>(), It.IsAny<IEnumerable<object>>(), It.IsAny<CancellationToken>()))
              .Callback<Transaction, string, IEnumerable<object>, CancellationToken>((_, command, values, _) => Keep(command, values))
              .ThrowsAsync(stop);
        client.Setup(c => c.ReaderAsync(It.IsAny<Transaction>(), It.IsAny<string>(), It.IsAny<IEnumerable<object>>()))
              .Callback<Transaction, string, IEnumerable<object>>((_, command, values) => Keep(command, values))
              .ThrowsAsync(stop);
        client.Setup(c => c.ReaderAsync(It.IsAny<Transaction>(), It.IsAny<string>(), It.IsAny<object[]>()))
              .Callback<Transaction, string, object[]>((_, command, values) => Keep(command, values))
              .ThrowsAsync(stop);
        client.Setup(c => c.ReaderAsync(It.IsAny<string>(), It.IsAny<IEnumerable<object>>()))
              .Callback<string, IEnumerable<object>>((command, values) => Keep(command, values))
              .ThrowsAsync(stop);
        client.Setup(c => c.ReaderAsync(It.IsAny<string>(), It.IsAny<object[]>()))
              .Callback<string, object[]>((command, values) => Keep(command, values))
              .ThrowsAsync(stop);

        IEntityManager database = new EntityManager(client.Object);
        NodeService service = new(database, new EmbeddingCapability(false), new UnitOfWorkRunner(database, new NodeChangeFeed(), []));
        NodePathFilter filter = new() { Path = path, Count = 20 };

        Assert.CatchAsync<NotSupportedException>(() => service.ListPagedByPath(filter, CallerId, isAdmin, CancellationToken.None));
        Assert.That(sql, Is.Not.Null.And.Contain("nodelink"), "the statement must be captured before anything is measured");
        return (sql!, parameters);
    }

    static string PathOfDepth(int furtherSegments) => "[id:1]" + string.Concat(Enumerable.Repeat("/[type:task]", furtherSegments));

    static void AssertConstantIncrement(string dialect, bool isAdmin, Func<(string Sql, object[] Parameters), int> measure, int tolerance)
    {
        int previous = measure(Capture(dialect, PathOfDepth(1), isAdmin));
        int? first = null;
        for (int depth = 2; depth <= Depths; depth++)
        {
            int current = measure(Capture(dialect, PathOfDepth(depth), isAdmin));
            int increment = current - previous;
            first ??= increment;
            Assert.That(increment, Is.GreaterThan(0), $"the step to {depth} further segments must add to the statement");
            Assert.That(increment, Is.EqualTo(first.Value).Within(tolerance), $"the step to {depth} further segments must add as much as the step to 2");
            previous = current;
        }
    }

    [TestCase("Postgres")]
    [TestCase("Sqlite")]
    [Parallelizable]
    public void ListPagedByPath_NonAdminDeeperPath_ParameterCountGrowsByConstant(string dialect)
        => AssertConstantIncrement(dialect, false, statement => statement.Parameters.Length, 0);

    [TestCase("Postgres")]
    [TestCase("Sqlite")]
    [Parallelizable]
    public void ListPagedByPath_AdminDeeperPath_ParameterCountGrowsByConstant(string dialect)
        => AssertConstantIncrement(dialect, true, statement => statement.Parameters.Length, 0);

    [TestCase("Postgres")]
    [TestCase("Sqlite")]
    [Parallelizable]
    public void ListPagedByPath_NonAdminDeeperPath_SqlLengthGrowsByBoundedAmount(string dialect)
        => AssertConstantIncrement(dialect, false, statement => statement.Sql.Length, 32);

    [TestCase("Postgres")]
    [TestCase("Sqlite")]
    [Parallelizable]
    public void ListPagedByPath_AdminDeeperPath_SqlLengthGrowsByBoundedAmount(string dialect)
        => AssertConstantIncrement(dialect, true, statement => statement.Sql.Length, 32);

    [TestCase("Postgres")]
    [TestCase("Sqlite")]
    [Parallelizable]
    public void ListPagedByPath_FourSegments_EachHopSetRenderedOnce(string dialect)
    {
        (_, object[] parameters) = Capture(dialect, "[id:1]/[status:alpha]/[status:beta]/[status:gamma]", false);

        object[] values = parameters.SelectMany(p => p is Array array ? array.Cast<object>() : [p]).ToArray();

        Assert.Multiple(() => {
            Assert.That(values.Count(v => v is "alpha"), Is.EqualTo(1));
            Assert.That(values.Count(v => v is "beta"), Is.EqualTo(1));
            Assert.That(values.Count(v => v is "gamma"), Is.EqualTo(1));
            Assert.That(values.Count(v => v is CallerId), Is.EqualTo(8), "each of the four gated sets binds the caller twice");
        });
    }

    [TestCase("Postgres")]
    [TestCase("Sqlite")]
    [Parallelizable]
    public void ListPagedByPath_AdminPath_BindsNoCaller(string dialect)
    {
        (_, object[] nonAdmin) = Capture(dialect, PathOfDepth(2), false);
        (_, object[] admin) = Capture(dialect, PathOfDepth(2), true);

        Assert.Multiple(() => {
            Assert.That(nonAdmin, Does.Contain(CallerId), "the gate must be visible for a non-admin before its absence means anything");
            Assert.That(admin, Does.Not.Contain(CallerId));
        });
    }
}
