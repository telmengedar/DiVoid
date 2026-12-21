using Backend.Modules;
using Backend.Services.Embeddings;
using Backend.tests.Fixtures;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Pooshit.Http;
using Pooshit.Http.Paths;

namespace Backend.tests.Tests;

/// <summary>
/// pins which producer values the Local module claims, where it keeps the model files and that the host lists it
/// </summary>
[TestFixture, Parallelizable]
public class LocalEmbeddingModuleTests {

    static IConfiguration Configuration(string databaseType, string? producer = null, string? modelPath = null) {
        Dictionary<string, string?> settings = new() { ["Database:Type"] = databaseType };
        if (producer != null)
            settings["Embedding:Producer"] = producer;
        if (modelPath != null)
            settings["Embedding:ModelPath"] = modelPath;
        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }

    static ServiceCollection Registered(IConfiguration configuration) {
        ServiceCollection services = new();
        services.AddLogging();
        new LocalEmbeddingModule().ConfigureServices(services, configuration);
        return services;
    }

    static bool RegistersProducer(IConfiguration configuration) => Registered(configuration).Any(d => d.ServiceType == typeof(IEmbeddingProducer));


    [Test, Parallelizable, Category("Unit")]
    [Description("A database without a configured producer embeds locally, which is the default for everyone but GCP, and the value matches in any letter case.")]
    [TestCase(null)]
    [TestCase("Local")]
    [TestCase("local")]
    [TestCase("LOCAL")]
    public void ConfigureServices_ProducerUnsetOrLocal_RegistersLocalProducer(string? producer) {
        using ServiceProvider provider = Registered(Configuration("PostgreSQL", producer)).BuildServiceProvider();

        IEmbeddingProducer registered = provider.GetRequiredService<IEmbeddingProducer>();

        Assert.Multiple(() => {
            Assert.That(registered, Is.TypeOf<LocalEmbeddingProducer>());
            Assert.That(registered.Model, Is.EqualTo("embeddinggemma-2"));
        });
    }


    [Test, Parallelizable, Category("Unit")]
    [Description("The module does not claim the value of another producer.")]
    [TestCase("PostgresFunction")]
    [TestCase("Ollama")]
    public void ConfigureServices_ProducerNamedOther_RegistersNothing(string producer) {
        Assert.That(RegistersProducer(Configuration("PostgreSQL", "Local")), Is.True, "the module must register for its own value, otherwise the empty result proves nothing");

        Assert.That(RegistersProducer(Configuration("PostgreSQL", producer)), Is.False);
    }


    [Test, Parallelizable, Category("Unit")]
    [Description("Building the local producer reads and creates nothing, so a host without model files can start.")]
    public void ConfigureServices_LocalProducerResolved_TouchesNoFile() {
        string modelPath = Path.Combine(Path.GetTempPath(), "divoid-model-" + Guid.NewGuid().ToString("N"));
        using ServiceProvider provider = Registered(Configuration("PostgreSQL", "Local", modelPath)).BuildServiceProvider();

        provider.GetRequiredService<IEmbeddingProducer>();
        provider.GetRequiredService<IEmbeddingModelFiles>();

        Assert.That(Directory.Exists(modelPath), Is.False);
    }


    [Test, Parallelizable, Category("Unit")]
    [Description("The model files are kept in the configured model path.")]
    public void ConfigureServices_ModelPathSet_AcquiresFilesInConfiguredDirectory() {
        using TemporaryDirectory modelPath = new(false);
        Mock<IHttpService> http = new();
        http.Setup(h => h.Get<HttpResponseMessage>(It.IsAny<string>(), It.IsAny<HttpOptions>())).ThrowsAsync(new HttpRequestException("offline"));
        ServiceCollection services = Registered(Configuration("PostgreSQL", "Local", modelPath.Path));
        services.AddSingleton(http.Object);
        using ServiceProvider provider = services.BuildServiceProvider();

        InvalidOperationException? exception = Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetRequiredService<IEmbeddingModelFiles>().EnsureAsync(CancellationToken.None));

        Assert.That(exception!.Message, Does.Contain(Path.Combine(modelPath.Path, "model_quantized.onnx")));
    }


    [Test, Parallelizable, Category("Unit")]
    [Description("Without a model path the files go to models/embeddinggemma-2 below the working directory.")]
    public void ConfigureServices_ModelPathUnset_AcquiresFilesBelowWorkingDirectory() {
        Mock<IHttpService> http = new();
        http.Setup(h => h.Get<HttpResponseMessage>(It.IsAny<string>(), It.IsAny<HttpOptions>())).ThrowsAsync(new HttpRequestException("offline"));
        string expected = Path.GetFullPath(Path.Combine("models", "embeddinggemma-2"));
        ServiceCollection services = Registered(Configuration("PostgreSQL"));
        services.AddSingleton(http.Object);
        using ServiceProvider provider = services.BuildServiceProvider();
        try {
            InvalidOperationException? exception = Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetRequiredService<IEmbeddingModelFiles>().EnsureAsync(CancellationToken.None));

            Assert.That(exception!.Message, Does.Contain(Path.Combine(expected, "model_quantized.onnx")));
        } finally {
            if (Directory.Exists(expected))
                Directory.Delete(expected, true);
        }
    }


    [Test, Parallelizable, Category("Unit")]
    [Description("A host on SQLite starts and serves with an empty model directory and acquires nothing.")]
    public async Task Startup_SqliteWithEmptyModelDirectory_ServesWithoutAcquiringModelFiles() {
        using TemporaryDirectory modelPath = new();
        using WebApplicationFactory<Backend.Host.Program> factory = TestSetup.CreateTestFactory<Backend.Host.Program>(configuration: new Dictionary<string, string?> { ["Embedding:ModelPath"] = modelPath.Path });
        IHttpService http = TestSetup.HttpServiceFor(factory);

        HttpResponseMessage response = await http.Get<HttpResponseMessage>(Rest.Path(TestSetup.BaseUrl, "api", "health"));

        Assert.Multiple(() => {
            Assert.That(factory.Services.GetServices<IEmbeddingProducer>(), Is.Not.Empty, "the host must register the Local producer, otherwise the empty directory proves nothing");
            Assert.That(response.IsSuccessStatusCode, Is.True);
            Assert.That(Directory.GetFileSystemEntries(modelPath.Path), Is.Empty);
        });
    }


    [Test, Parallelizable, Category("Unit")]
    [Description("The host lists the module, so the unset value yields the Local producer in the host's own container.")]
    public void Host_ProducerUnset_RegistersLocalProducer() {
        using WebApplicationFactory<Backend.Host.Program> control = TestSetup.CreateTestFactory<Backend.Host.Program>(configuration: new Dictionary<string, string?> { ["Embedding:Producer"] = "PostgresFunction" });
        using WebApplicationFactory<Backend.Host.Program> factory = TestSetup.CreateTestFactory<Backend.Host.Program>();

        Assert.That(control.Services.GetServices<IEmbeddingProducer>(), Is.Not.Empty.And.None.TypeOf<LocalEmbeddingProducer>(), "the PostgresFunction value must register the function producer and no Local producer, otherwise the host registers the Local producer for everyone");
        Assert.That(factory.Services.GetServices<IEmbeddingProducer>().Select(p => p.GetType()), Is.EqualTo(new[] { typeof(LocalEmbeddingProducer) }));
    }
}
