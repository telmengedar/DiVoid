using Backend.Services.ChangeStreams;
using Backend.Services.Transactions;
using System.IO;
using System.Text;
using System.Threading;
using Backend.tests.Fixtures;
using Backend.Models.Nodes;
using Backend.Services.Embeddings;
using Backend.Services.Nodes;
using NUnit.Framework;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.AspNetCore.Services.Formatters.DataStream;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>
/// manual-lane Postgres tests of the exclusion filters against ranked pages on a real pgvector column
/// </summary>
[TestFixture, Parallelizable]
public class ExcludePostgresManualTests
{
    static async Task<Page<NodeDetails>> Read(AsyncPageResponseWriter<NodeDetails> writer)
    {
        using MemoryStream stream = new();
        await writer.Write(stream);
        return Json.Read<Page<NodeDetails>>(Encoding.UTF8.GetString(stream.ToArray()));
    }

    static async Task<long[]> RankedIds(NodeService service, NodeFilter filter)
    {
        Page<NodeDetails> page = await Read(await service.ListPaged(filter, callerId: 0, isAdmin: true));
        return page.Result.Select(n => n.Id!.Value).ToArray();
    }

    [Test, Parallelizable]
    [Explicit("Manual Postgres test - requires POSTGRES_CONNECTION to a superuser connection with the pgvector extension available.")]
    [Category("PostgresManual")]
    [Description("DiVoid #45735: search, list and path pages are filled with eligible rows and total counts only those")]
    public async Task ListPaged_ExcludeStatusOnSearchListAndPath_TotalMatches()
    {
        using EmbeddingPostgresDatabase database = new();
        await database.Start();
        NodeService service = new(database.Entities, new EmbeddingCapability(true, EmbeddingProducers.Function), new UnitOfWorkRunner(database.Entities, new ChangeHub(), []));
        const string probe = "status-probe";
        long[] excluded = new long[3];
        for (int i = 0; i < excluded.Length; i++)
            excluded[i] = (await service.CreateNode(new NodeDetails { Type = "session-log", Name = probe, Status = "closed" }, callerId: 0)).Id!.Value;
        long[] eligible = new long[5];
        for (int i = 0; i < eligible.Length; i++)
            eligible[i] = (await service.CreateNode(new NodeDetails { Type = "session-log", Name = $"eligible-{i}" }, callerId: 0)).Id!.Value;

        Page<NodeDetails> control = await Read(await service.ListPaged(new() { Query = probe, Count = 3 }, callerId: 0, isAdmin: true));
        Page<NodeDetails> search = await Read(await service.ListPaged(new() { Query = probe, Count = 3, ExcludeStatus = ["closed"] }, callerId: 0, isAdmin: true));
        Page<NodeDetails> list = await Read(await service.ListPaged(new() { Sort = "id", Count = 3, ExcludeStatus = ["clo%"] }, callerId: 0, isAdmin: true));
        Page<NodeDetails> path = await Read(await service.ListPagedByPath(new() { Path = "[type:session-log]", Sort = "id", Count = 3, ExcludeStatus = ["closed"] }, callerId: 0, isAdmin: true, CancellationToken.None));
        Page<NodeDetails> rankedPath = await Read(await service.ListPagedByPath(new() { Path = "[type:session-log]", Query = probe, Count = 3, ExcludeStatus = ["closed"] }, callerId: 0, isAdmin: true, CancellationToken.None));

        Assert.Multiple(() => {
            Assert.That(control.Result.Select(n => n.Id), Is.EquivalentTo(excluded), "control: the nodes to be excluded must outrank the eligible ones");
            Assert.That(search.Result, Has.Length.EqualTo(3));
            Assert.That(search.Result.Select(n => n.Id), Is.SubsetOf(eligible));
            Assert.That(search.Total, Is.EqualTo(5));
            Assert.That(list.Result.Select(n => n.Id), Is.EqualTo(eligible.Take(3)));
            Assert.That(list.Total, Is.EqualTo(5));
            Assert.That(path.Result.Select(n => n.Id), Is.EqualTo(eligible.Take(3)));
            Assert.That(path.Total, Is.EqualTo(5));
            Assert.That(rankedPath.Result, Has.Length.EqualTo(3));
            Assert.That(rankedPath.Result.Select(n => n.Id), Is.SubsetOf(eligible));
            Assert.That(rankedPath.Total, Is.EqualTo(5));
        });
    }

    [Test, Parallelizable]
    [Explicit("Manual Postgres test - requires POSTGRES_CONNECTION to a superuser connection with the pgvector extension available.")]
    [Category("PostgresManual")]
    [Description("DiVoid #13604: a ranked page is filled with eligible rows when the better-ranked rows are excluded")]
    public async Task ExcludeName_Postgres_RankedPageFilledWithEligibleRows()
    {
        using EmbeddingPostgresDatabase database = new();
        await database.Start();
        NodeService service = new(database.Entities, new EmbeddingCapability(true, EmbeddingProducers.Function), new UnitOfWorkRunner(database.Entities, new ChangeHub(), []));
        const string probe = "processor-run-probe";
        long[] excluded = new long[3];
        for (int i = 0; i < excluded.Length; i++)
            excluded[i] = (await service.CreateNode(new NodeDetails { Type = "session-log", Name = probe }, callerId: 0)).Id!.Value;
        long[] eligible = new long[5];
        for (int i = 0; i < eligible.Length; i++)
            eligible[i] = (await service.CreateNode(new NodeDetails { Type = "session-log", Name = $"eligible-{i}" }, callerId: 0)).Id!.Value;

        long[] control = await RankedIds(service, new() { Query = probe, Count = 3 });
        long[] filtered = await RankedIds(service, new() { Query = probe, Count = 3, ExcludeName = ["processor-run-%"] });

        Assert.Multiple(() => {
            Assert.That(control, Is.EquivalentTo(excluded), "control: the nodes to be excluded must outrank the eligible ones");
            Assert.That(filtered, Has.Length.EqualTo(3));
            Assert.That(filtered, Is.SubsetOf(eligible));
        });
    }
}
