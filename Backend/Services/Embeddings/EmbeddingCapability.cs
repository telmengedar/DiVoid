namespace Backend.Services.Embeddings;

/// <summary>
/// singleton implementation of <see cref="IEmbeddingCapability"/>.
/// constructed once at startup with the result of the Database:Type check and the registered producer, if any.
/// </summary>
public class EmbeddingCapability(bool isEnabled, IEmbeddingProducer producer = null) : IEmbeddingCapability {

    /// <inheritdoc />
    public bool IsEnabled { get; } = isEnabled;

    /// <inheritdoc />
    public IEmbeddingProducer Producer { get; } = producer;
}
