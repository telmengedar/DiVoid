using Backend.Services.Embeddings;
using Pooshit.Ocelot.Entities.Operations;
using Pooshit.Ocelot.Tokens;
using Pooshit.Ocelot.Tokens.Values;

namespace Backend.tests.Fixtures;

/// <summary>
/// producer which renders the SQL of an <c>embedding()</c> function call, pairing with the stub function of <see cref="EmbeddingPostgresDatabase"/>
/// </summary>
public class StubFunctionEmbeddingProducer : IEmbeddingProducer
{
    /// <summary>
    /// model identifier passed to <c>embedding()</c>
    /// </summary>
    public const string ModelId = "gemini-embedding-001";

    /// <inheritdoc />
    public string Model => ModelId;

    /// <inheritdoc />
    public ISqlToken Embed(string text, EmbeddingPurpose purpose) {
        ISqlToken embedding = DB.CustomFunction("embedding", DB.Constant(ModelId), DB.Constant(text));
        ISqlToken vector = DB.Value<object>(v => DB.Cast(embedding, CastType.Vector));
        return DB.CustomFunction("subvector", vector, DB.Constant(1), DB.Constant(EmbeddingExpression.Dimensions));
    }

    /// <inheritdoc />
    public Task<ISqlToken[]> EmbedManyAsync(IReadOnlyList<string> texts, EmbeddingPurpose purpose, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(texts.Select(text => Embed(text, purpose)).ToArray());
    }

    /// <inheritdoc />
    public Task PrepareAsync(CancellationToken cancellationToken) {
        return Task.CompletedTask;
    }
}
