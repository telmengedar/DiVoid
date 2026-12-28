using System.Text;
using System.Text.RegularExpressions;
using Backend.Models.Nodes;
using Backend.Services.Embeddings;
using Backend.tests.Fixtures;
using Moq;
using NUnit.Framework;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Entities.Operations.Prepared;
using Pooshit.Ocelot.Info;

namespace Backend.tests.Tests;

/// <summary>
/// pins the single UPDATE which every embedding write path builds
/// </summary>
[TestFixture, Parallelizable]
public class EmbeddingWriteTests
{
    static async Task<PreparedOperation> Prepare(long nodeId, string? name, byte[]? content, string? contentType, IEmbeddingProducer? producer)
    {
        Mock<IDBClient> client = new();
        client.SetupGet(c => c.DBInfo).Returns(new PostgreInfo());

        return (await EmbeddingWrite.BuildAsync(new EntityManager(client.Object), nodeId, name!, content!, contentType!, producer!)).Prepare();
    }

    static Task<PreparedOperation> Prepare(long nodeId, string? name, byte[]? content, string? contentType) => Prepare(nodeId, name, content, contentType, EmbeddingProducers.Function);

    static string Render(PreparedOperation prepared)
    {
        string sql = Regex.Replace(prepared.CommandText, @"\s+", " ");
        return Regex.Replace(sql, @"@(\d+)", m => Convert.ToString(prepared.ConstantParameters[int.Parse(m.Groups[1].Value) - 1], System.Globalization.CultureInfo.InvariantCulture) ?? "NULL");
    }

    [Test, Parallelizable]
    [Description("DiVoid #16207: an embeddable input is written as the embedding of its composed text to the row with the given id only")]
    public async Task BuildAsync_EmbeddableInput_SetsEmbeddingOfComposedTextForNodeId()
    {
        string sql = Render(await Prepare(42, "name", Encoding.UTF8.GetBytes("body"), "text/markdown"));

        Assert.That(sql, Does.Match(@"^UPDATE node SET ""embedding"" = subvector \( \( embedding \( gemini-embedding-001 , name\n\nbody \) ::vector \) , 1 , 768 \) WHERE .*""id"" = 42$"));
    }

    [Test, Parallelizable]
    [Description("DiVoid #16207: an input without embeddable surface clears the embedding of the row with the given id only")]
    public async Task BuildAsync_NoSurface_SetsEmbeddingNullForNodeId()
    {
        string sql = Render(await Prepare(42, "  ", null, null));

        Assert.That(sql, Does.Match(@"^UPDATE node SET ""embedding"" = NULL WHERE .*""id"" = 42$"));
    }

    [Test, Parallelizable, Category("Unit")]
    [Description("An embeddable input is written as NULL when no producer is active, so a vector the write made stale does not survive.")]
    public async Task BuildAsync_EmbeddableInputWithoutProducer_SetsEmbeddingNullForNodeId()
    {
        Assert.That(Render(await Prepare(42, "name", Encoding.UTF8.GetBytes("body"), "text/markdown")), Does.Contain("embedding ("), "the input must be embeddable with a producer, otherwise the NULL below proves nothing");

        string sql = Render(await Prepare(42, "name", Encoding.UTF8.GetBytes("body"), "text/markdown", null));

        Assert.That(sql, Does.Match(@"^UPDATE node SET ""embedding"" = NULL WHERE .*""id"" = 42$"));
    }
}
