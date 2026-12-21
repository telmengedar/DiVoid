using Backend.Extensions.Startup;
using Backend.Modules;
using Backend.Services.Embeddings;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.tests.Tests;

/// <summary>
/// pins which producer values the PostgresFunction module claims and that the host lists it
/// </summary>
[TestFixture, Parallelizable, Category("Unit")]
public class PostgresFunctionEmbeddingModuleTests {

    static IConfiguration Configuration(string databaseType, string? producer) {
        Dictionary<string, string?> settings = new() { ["Database:Type"] = databaseType };
        if (producer != null)
            settings["Embedding:Producer"] = producer;
        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }

    static ServiceCollection Registered(IConfiguration configuration) {
        ServiceCollection services = new();
        services.AddLogging();
        new PostgresFunctionEmbeddingModule().ConfigureServices(services, configuration);
        return services;
    }

    [Test, Parallelizable]
    [Description("PostgresFunction keeps the GCP deployment on the embedding() SQL function, in any letter case.")]
    [TestCase("PostgresFunction")]
    [TestCase("postgresfunction")]
    [TestCase("POSTGRESFUNCTION")]
    public void ConfigureServices_ProducerNamedPostgresFunction_RegistersFunctionProducer(string producer) {
        using ServiceProvider provider = Registered(Configuration("PostgreSQL", producer)).BuildServiceProvider();

        IEmbeddingProducer registered = provider.GetRequiredService<IEmbeddingProducer>();

        Assert.Multiple(() => {
            Assert.That(registered, Is.TypeOf<PostgresFunctionEmbeddingProducer>());
            Assert.That(registered.Model, Is.EqualTo("gemini-embedding-001"));
        });
    }

    [Test, Parallelizable]
    [Description("The module does not claim the unset value, which stays with the default producer.")]
    [TestCase(null)]
    [TestCase("Local")]
    [TestCase("Ollama")]
    public void ConfigureServices_ProducerUnsetOrOther_RegistersNothing(string? producer) {
        ServiceCollection services = Registered(Configuration("PostgreSQL", "PostgresFunction"));
        Assert.That(services.Any(d => d.ServiceType == typeof(IEmbeddingProducer)), Is.True, "the module must register for its own value, otherwise the empty result proves nothing");

        Assert.That(Registered(Configuration("PostgreSQL", producer)).Any(d => d.ServiceType == typeof(IEmbeddingProducer)), Is.False);
    }

    [Test, Parallelizable]
    [Description("With PostgresFunction configured the capability exposes the module's producer on PostgreSQL and none on SQLite.")]
    [TestCase("Postgres", true)]
    [TestCase("Sqlite", false)]
    public void ConfigureServices_FunctionProducerConfigured_ExposesProducerOnlyOnVectorDatabase(string databaseType, bool enabled) {
        IConfiguration configuration = Configuration(databaseType, "PostgresFunction");
        ServiceCollection services = Registered(configuration);
        services.AddEmbedding(configuration);
        using ServiceProvider provider = services.BuildServiceProvider();

        IEmbeddingCapability capability = provider.GetRequiredService<IEmbeddingCapability>();

        Assert.Multiple(() => {
            Assert.That(capability.Producer is PostgresFunctionEmbeddingProducer, Is.EqualTo(enabled));
            Assert.That(capability.IsEnabled, Is.EqualTo(enabled));
        });
    }

    [Test, Parallelizable]
    [Description("The host lists the module, so PostgresFunction yields the function producer in the host's own container.")]
    public void Host_ProducerPostgresFunction_RegistersFunctionProducer() {
        using WebApplicationFactory<Backend.Host.Program> control = TestSetup.CreateTestFactory<Backend.Host.Program>(configuration: new Dictionary<string, string?> { ["Embedding:Producer"] = "Local" });
        using WebApplicationFactory<Backend.Host.Program> factory = TestSetup.CreateTestFactory<Backend.Host.Program>(configuration: new Dictionary<string, string?> { ["Embedding:Producer"] = "PostgresFunction" });

        Assert.That(control.Services.GetServices<IEmbeddingProducer>(), Is.Not.Empty.And.None.TypeOf<PostgresFunctionEmbeddingProducer>(), "the Local value must register the Local producer and no function producer, otherwise the host registers the function producer for everyone");
        Assert.That(factory.Services.GetServices<IEmbeddingProducer>().Select(p => p.GetType()), Is.EqualTo(new[] { typeof(PostgresFunctionEmbeddingProducer) }));
    }
}
