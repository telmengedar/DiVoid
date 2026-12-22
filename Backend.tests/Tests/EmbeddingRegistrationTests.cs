using Backend.Extensions.Startup;
using Backend.Services.Embeddings;
using Backend.tests.Fixtures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Backend.tests.Tests;

/// <summary>
/// pins how the registration derives the embedding capability from the database type and the registered producers
/// </summary>
[TestFixture, Parallelizable]
public class EmbeddingRegistrationTests {

    static IConfiguration Configuration(string databaseType, string? producer = null) {
        Dictionary<string, string?> settings = new() { ["Database:Type"] = databaseType };
        if (producer != null)
            settings["Embedding:Producer"] = producer;
        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }

    static ServiceProvider Provider(IConfiguration configuration) {
        return new ServiceCollection().AddLogging().AddEmbedding(configuration).BuildServiceProvider();
    }


    [Test, Parallelizable]
    [Description("A producer name nothing claims refuses when the capability resolves and names the value without listing accepted values.")]
    public void AddEmbedding_ProducerNamedButUnclaimed_ThrowsNamingValue() {
        using ServiceProvider provider = Provider(Configuration("PostgreSQL", "Ollama"));

        InvalidOperationException? exception = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IEmbeddingCapability>());

        Assert.Multiple(() => {
            Assert.That(exception, Is.Not.Null);
            Assert.That(exception!.Message, Does.Contain("Ollama"));
            Assert.That(exception.Message, Does.Not.Contain("Local"));
            Assert.That(exception.Message, Does.Not.Contain("PostgresFunction"));
        });
    }


    [Test, Parallelizable]
    [Description("The core claims no producer name but Local, so PostgresFunction without a module that supplies it refuses and names the value.")]
    public void AddEmbedding_PostgresFunctionWithoutModule_ThrowsNamingValue() {
        using ServiceProvider provider = Provider(Configuration("PostgreSQL", "PostgresFunction"));

        InvalidOperationException? exception = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IEmbeddingCapability>());

        Assert.That(exception!.Message, Does.Contain("PostgresFunction"));
    }


    [Test, Parallelizable]
    [Description("Two producers on a vector database refuse when the capability resolves and name both.")]
    public void AddEmbedding_TwoProducersRegistered_ThrowsNamingBoth() {
        using ServiceProvider provider = new ServiceCollection().AddLogging()
            .AddSingleton<IEmbeddingProducer, RecordingEmbeddingProducer>()
            .AddSingleton<IEmbeddingProducer, StubFunctionEmbeddingProducer>()
            .AddEmbedding(Configuration("PostgreSQL", "Recording")).BuildServiceProvider();

        InvalidOperationException? exception = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IEmbeddingCapability>());

        Assert.Multiple(() => {
            Assert.That(exception!.Message, Does.Contain(nameof(RecordingEmbeddingProducer)));
            Assert.That(exception.Message, Does.Contain(nameof(StubFunctionEmbeddingProducer)));
        });
    }


    [Test, Parallelizable]
    [Description("A producer a module registered is the active one on a vector database.")]
    public void AddEmbedding_ModuleProducerClaimed_ExposesItAsActiveProducer() {
        RecordingEmbeddingProducer registered = new();
        using ServiceProvider provider = new ServiceCollection().AddLogging().AddSingleton<IEmbeddingProducer>(registered)
            .AddEmbedding(Configuration("PostgreSQL", "Recording")).BuildServiceProvider();

        IEmbeddingCapability capability = provider.GetRequiredService<IEmbeddingCapability>();

        Assert.Multiple(() => {
            Assert.That(capability.IsEnabled, Is.True);
            Assert.That(capability.Producer, Is.SameAs(registered));
        });
    }


    [Test, Parallelizable]
    [Description("A producer registered on SQLite stays unexposed, so the capability stays disabled without a producer.")]
    public void AddEmbedding_SqliteWithRegisteredProducer_ExposesNoProducer() {
        using ServiceProvider provider = new ServiceCollection().AddLogging().AddSingleton<IEmbeddingProducer, RecordingEmbeddingProducer>()
            .AddEmbedding(Configuration("Sqlite", "Recording")).BuildServiceProvider();

        Assert.That(provider.GetServices<IEmbeddingProducer>(), Is.Not.Empty, "the producer must be registered, otherwise the capability shows nothing");
        IEmbeddingCapability capability = provider.GetRequiredService<IEmbeddingCapability>();

        Assert.Multiple(() => {
            Assert.That(capability.IsEnabled, Is.False);
            Assert.That(capability.Producer, Is.Null);
        });
    }


    [Test, Parallelizable]
    [Description("SQLite has no embeddings, so the producer setting is not read, an invalid value does not matter and no producer is registered.")]
    [TestCase(null)]
    [TestCase("Local")]
    [TestCase("Ollama")]
    public void AddEmbedding_Sqlite_IgnoresProducerSetting(string? producer) {
        using ServiceProvider provider = Provider(Configuration("Sqlite", producer));

        IEmbeddingCapability capability = provider.GetRequiredService<IEmbeddingCapability>();

        Assert.Multiple(() => {
            Assert.That(capability.IsEnabled, Is.False);
            Assert.That(capability.Producer, Is.Null);
        });
    }
}
