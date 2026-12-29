using System.Text;
using Backend.Models.Nodes;
using Backend.Services.Embeddings;
using Backend.Services.ChangeStreams;
using Backend.Services.Nodes;
using Backend.Services.Transactions;
using Backend.tests.Fixtures;
using NUnit.Framework;
using Pooshit.AspNetCore.Services.Patches;

namespace Backend.tests.Tests;

/// <summary>
/// manual-lane Postgres test of the writes on a vector store without an active producer, which clear the vector they would have recomputed
/// </summary>
[TestFixture, Parallelizable]
public class NodeWriteWithoutProducerPostgresManualTests {
    static bool HasVector(PgvectorBareDatabase database, long id) => database.Scalar<bool>($"SELECT embedding IS NOT NULL FROM node WHERE id = {id}");

    static NodeService WithProducer(PgvectorBareDatabase database) {
        return new NodeService(database.AdminEntities, new EmbeddingCapability(true, new HashedWordEmbeddingProducer()), new UnitOfWorkRunner(database.AdminEntities, new ChangeHub(), []));
    }

    static NodeService WithoutProducer(PgvectorBareDatabase database) {
        return new NodeService(database.AdminEntities, new EmbeddingCapability(true), new UnitOfWorkRunner(database.AdminEntities, new ChangeHub(), []));
    }

    static async Task<long> EmbeddedNode(PgvectorBareDatabase database, string content = "stored text") {
        await PgvectorBareDatabase.Start(database.AdminEntities);
        NodeService service = WithProducer(database);
        long id = (await service.CreateNode(new NodeDetails { Type = "documentation", Name = "embedded node" }, callerId: 0)).Id!.Value;
        await service.UploadContent(id, "text/markdown", new MemoryStream(Encoding.UTF8.GetBytes(content)), callerId: 0, isAdmin: true);
        Assert.That(HasVector(database, id), Is.True, "the node must start with a vector, otherwise clearing it proves nothing");
        return id;
    }


    [Test, Parallelizable]
    [Explicit("Manual Postgres test - requires POSTGRES_CONNECTION to a superuser connection with the pgvector extension available.")]
    [Category("PostgresManual")]
    [Description("A content upload clears the stored vector when no producer is active.")]
    public async Task UploadContent_VectorStoreWithoutProducer_ClearsStoredVector() {
        using PgvectorBareDatabase database = new();
        long id = await EmbeddedNode(database);

        await WithoutProducer(database).UploadContent(id, "text/markdown", new MemoryStream("replaced text"u8.ToArray()), callerId: 0, isAdmin: true);

        Assert.That(HasVector(database, id), Is.False);
    }


    [Test, Parallelizable]
    [Explicit("Manual Postgres test - requires POSTGRES_CONNECTION to a superuser connection with the pgvector extension available.")]
    [Category("PostgresManual")]
    [Description("A rename clears the stored vector when no producer is active.")]
    public async Task Patch_NameChangedWithoutProducer_ClearsStoredVector() {
        using PgvectorBareDatabase database = new();
        long id = await EmbeddedNode(database);

        await WithoutProducer(database).Patch(id, [new PatchOperation { Op = "replace", Path = "/name", Value = "renamed node" }], callerId: 0, isAdmin: true, CancellationToken.None);

        Assert.That(HasVector(database, id), Is.False);
    }


    [Test, Parallelizable]
    [Explicit("Manual Postgres test - requires POSTGRES_CONNECTION to a superuser connection with the pgvector extension available.")]
    [Category("PostgresManual")]
    [Description("A content edit clears the stored vector when no producer is active.")]
    public async Task PatchContent_VectorStoreWithoutProducer_ClearsStoredVector() {
        using PgvectorBareDatabase database = new();
        long id = await EmbeddedNode(database);

        await WithoutProducer(database).PatchContent(id, [new ContentEdit { Unit = ContentEditUnit.Char, Start = 0, Length = 6, Value = "edited" }], callerId: 0, isAdmin: true, CancellationToken.None);

        Assert.That(HasVector(database, id), Is.False);
    }


    [Test, Parallelizable]
    [Explicit("Manual Postgres test - requires POSTGRES_CONNECTION to a superuser connection with the pgvector extension available.")]
    [Category("PostgresManual")]
    [Description("A node is created without a vector and without failing when no producer is active.")]
    public async Task CreateNode_VectorStoreWithoutProducer_StoresNoVector() {
        using PgvectorBareDatabase database = new();
        await PgvectorBareDatabase.Start(database.AdminEntities);

        NodeDetails created = await WithoutProducer(database).CreateNode(new NodeDetails { Type = "documentation", Name = "no producer" }, callerId: 0);

        Assert.Multiple(() => {
            Assert.That(database.Scalar<long>($"SELECT count(*) FROM node WHERE id = {created.Id}"), Is.EqualTo(1), "the node must exist");
            Assert.That(HasVector(database, created.Id!.Value), Is.False);
        });
    }
}
