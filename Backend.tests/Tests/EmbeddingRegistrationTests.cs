using Backend.Extensions.Startup;
using Backend.Services.Embeddings;
using Backend.tests.Fixtures;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using NUnit.Framework;
using Pooshit.Http;

namespace Backend.tests.Tests;

/// <summary>
/// pins which embedding producer the registration selects and that selecting it touches no model file
/// </summary>
[TestFixture, Parallelizable]
public class EmbeddingRegistrationTests {

    static IConfiguration Configuration(string databaseType, string? producer = null, string? modelPath = null) {
        Dictionary<string, string?> settings = new() { ["Database:Type"] = databaseType };
        if (producer != null)
            settings["Embedding:Producer"] = producer;
        if (modelPath != null)
            settings["Embedding:ModelPath"] = modelPath;
        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }

    static ServiceProvider Provider(IConfiguration configuration) {
        return new ServiceCollection().AddLogging().AddEmbedding(configuration).BuildServiceProvider();
    }


    [Test, Parallelizable]
    [Description("A database without a configured producer embeds locally, which is the default for everyone but GCP.")]
    public void AddEmbedding_ProducerUnset_RegistersLocalProducer() {
        using ServiceProvider provider = Provider(Configuration("PostgreSQL"));

        IEmbeddingProducer producer = provider.GetRequiredService<IEmbeddingProducer>();

        Assert.Multiple(() => {
            Assert.That(producer, Is.TypeOf<LocalEmbeddingProducer>());
            Assert.That(producer.Model, Is.EqualTo("embeddinggemma-2"));
        });
    }


    [Test, Parallelizable]
    [Description("The producer name is matched without regard to case.")]
    [TestCase("Local")]
    [TestCase("local")]
    [TestCase("LOCAL")]
    public void AddEmbedding_LocalInAnyCase_RegistersLocalProducer(string producer) {
        using ServiceProvider provider = Provider(Configuration("PostgreSQL", producer));

        Assert.That(provider.GetRequiredService<IEmbeddingProducer>(), Is.TypeOf<LocalEmbeddingProducer>());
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


    [Test, Parallelizable]
    [Description("Building the local producer reads and creates nothing, so a host without model files can start.")]
    public void AddEmbedding_LocalProducerResolved_TouchesNoFile() {
        string modelPath = Path.Combine(Path.GetTempPath(), "divoid-model-" + Guid.NewGuid().ToString("N"));
        using ServiceProvider provider = Provider(Configuration("PostgreSQL", "Local", modelPath));

        provider.GetRequiredService<IEmbeddingProducer>();
        provider.GetRequiredService<IEmbeddingModelFiles>();

        Assert.That(Directory.Exists(modelPath), Is.False);
    }


    [Test, Parallelizable]
    [Description("The model files are kept in the configured model path.")]
    public void AddEmbedding_ModelPathSet_AcquiresFilesInConfiguredDirectory() {
        using TemporaryDirectory modelPath = new(false);
        Mock<IHttpService> http = new();
        http.Setup(h => h.Get<HttpResponseMessage>(It.IsAny<string>(), It.IsAny<HttpOptions>())).ThrowsAsync(new HttpRequestException("offline"));
        using ServiceProvider provider = new ServiceCollection().AddLogging().AddSingleton(http.Object).AddEmbedding(Configuration("PostgreSQL", "Local", modelPath.Path)).BuildServiceProvider();

        InvalidOperationException? exception = Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetRequiredService<IEmbeddingModelFiles>().EnsureAsync(CancellationToken.None));

        Assert.That(exception!.Message, Does.Contain(Path.Combine(modelPath.Path, "model_quantized.onnx")));
    }


    [Test, Parallelizable]
    [Description("Without a model path the files go to models/embeddinggemma-2 below the working directory.")]
    public void AddEmbedding_ModelPathUnset_AcquiresFilesBelowWorkingDirectory() {
        Mock<IHttpService> http = new();
        http.Setup(h => h.Get<HttpResponseMessage>(It.IsAny<string>(), It.IsAny<HttpOptions>())).ThrowsAsync(new HttpRequestException("offline"));
        string expected = Path.GetFullPath(Path.Combine("models", "embeddinggemma-2"));
        using ServiceProvider provider = new ServiceCollection().AddLogging().AddSingleton(http.Object).AddEmbedding(Configuration("PostgreSQL")).BuildServiceProvider();
        try {
            InvalidOperationException? exception = Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetRequiredService<IEmbeddingModelFiles>().EnsureAsync(CancellationToken.None));

            Assert.That(exception!.Message, Does.Contain(Path.Combine(expected, "model_quantized.onnx")));
        } finally {
            if (Directory.Exists(expected))
                Directory.Delete(expected, true);
        }
    }


    [Test, Parallelizable]
    [Description("A host on SQLite starts and serves with an empty model directory and acquires nothing.")]
    public async Task Startup_SqliteWithEmptyModelDirectory_ServesWithoutAcquiringModelFiles() {
        string modelPath = Path.Combine(Path.GetTempPath(), "divoid-model-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(modelPath);
        try {
            using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory().WithWebHostBuilder(builder => {
                builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?> { ["Embedding:ModelPath"] = modelPath }));
            });

            using HttpClient client = factory.CreateClient();
            HttpResponseMessage response = await client.GetAsync("/api/health");

            Assert.Multiple(() => {
                Assert.That(response.IsSuccessStatusCode, Is.True);
                Assert.That(Directory.GetFileSystemEntries(modelPath), Is.Empty);
            });
        } finally {
            Directory.Delete(modelPath, true);
        }
    }
}
