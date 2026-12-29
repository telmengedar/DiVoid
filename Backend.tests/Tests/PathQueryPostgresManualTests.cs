using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Backend.Init;
using Backend.Models.Nodes;
using Backend.Services.Embeddings;
using Backend.Services.ChangeStreams;
using Backend.Services.Nodes;
using Backend.Services.Transactions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.AspNetCore.Services.Formatters.DataStream;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Info;

namespace Backend.tests.Tests;

/// <summary>
/// manual-lane Postgres test of deep path queries driven through <see cref="NodeService.ListPagedByPath"/>
/// </summary>
[TestFixture]
public class PathQueryPostgresManualTests
{
    static async Task<List<long>> ResultIds(AsyncPageResponseWriter<NodeDetails> writer)
    {
        using MemoryStream stream = new();
        await writer.Write(stream);
        string json = Encoding.UTF8.GetString(stream.ToArray());
        return Json.Read<Page<NodeDetails>>(json).Result.Select(n => n.Id!.Value).ToList();
    }

    [Test]
    [Explicit("Manual Postgres smoke test — requires POSTGRES_CONNECTION and a running Postgres instance.")]
    [Category("PostgresManual")]
    [Description("Not parallelizable — sibling manual tests purge all Node rows in the shared Postgres connection.")]
    public async Task ListPagedByPath_StrangerTwelveSegments_ReturnsTerminal()
    {
        string connString = Environment.GetEnvironmentVariable("POSTGRES_CONNECTION")!;
        IEntityManager database = new EntityManager(ClientFactory.Create(() => new NpgsqlConnection(connString), new PostgreInfo(), true));
        await new DatabaseModelService(database, NullLogger<DatabaseModelService>.Instance, [], new ConfigurationBuilder().Build()).StartAsync(CancellationToken.None);
        NodeService service = new(database, new EmbeddingCapability(false), new UnitOfWorkRunner(database, new ChangeHub(), []));

        long[] chain = new long[12];
        for (int i = 0; i < chain.Length; i++)
        {
            chain[i] = (await service.CreateNode(new NodeDetails { Type = "task", Name = $"Chain{i}", Access = NodeAccess.Read }, callerId: 1)).Id!.Value;
            if (i > 0)
                await service.LinkNodes(chain[i - 1], chain[i], callerId: 1, isAdmin: true);
        }
        string path = $"[id:{chain[0]}]" + string.Concat(Enumerable.Repeat("/[]", chain.Length - 1));

        List<long> ids = await ResultIds(await service.ListPagedByPath(new NodePathFilter { Path = path, Count = 100 }, callerId: 2, isAdmin: false, CancellationToken.None));

        Assert.That(ids, Is.EquivalentTo(chain.Where((_, index) => index % 2 == 1)));
    }
}
