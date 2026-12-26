using Backend.Models;
using Backend.Models.Nodes;
using Backend.Services.ChangeStreams;
using Backend.Services.Embeddings;
using Backend.Services.Guides;
using Backend.Services.NodeChanges;
using Backend.Services.Nodes;
using Backend.Services.Onboarding;
using Backend.Services.Transactions;
using Microsoft.Extensions.Logging.Abstractions;
using Pooshit.Ocelot.Entities;

namespace Backend.tests.Fixtures;

/// <summary>
/// database with a writable copy of the shipped guides and the services which import them
/// </summary>
public sealed class GuideEnvironment : IDisposable {
    readonly DatabaseFixture database = new();
    readonly TemporaryDirectory directory = new();

    /// <summary>
    /// copies the guides of the test output into a directory of its own
    /// </summary>
    public GuideEnvironment() {
        foreach (string file in Directory.GetFiles(ShippedDirectory))
            File.Copy(file, Path.Combine(directory.Path, Path.GetFileName(file)));
    }

    /// <summary>
    /// directory of the guides which ship with the product
    /// </summary>
    public static string ShippedDirectory => Path.Combine(AppContext.BaseDirectory, "guides");

    /// <summary>
    /// database the guides are imported into
    /// </summary>
    public IEntityManager Database => database.EntityManager;

    /// <summary>
    /// log of the imports
    /// </summary>
    public ListLogger<GuideImportService> Log { get; } = new();

    /// <summary>
    /// service which changes nodes the way the instance would
    /// </summary>
    public NodeService Nodes => CreateNodes([]);

    /// <summary>
    /// service which holds the choice of the onboarding page
    /// </summary>
    public OnboardingService Onboarding => new(Database);

    /// <summary>
    /// imports the guides of the directory
    /// </summary>
    /// <param name="observers">node observers taking part in the writes</param>
    /// <returns>task to await</returns>
    public Task Import(params INodeChangeObserver[] observers) => Import(new EmbeddingCapability(false), observers);

    /// <summary>
    /// imports the guides of the directory with an embedding capability
    /// </summary>
    /// <param name="capability">embedding capability of the instance</param>
    /// <param name="observers">node observers taking part in the writes</param>
    /// <returns>task to await</returns>
    public Task Import(IEmbeddingCapability capability, params INodeChangeObserver[] observers) {
        return new GuideImportService(Database, Units(observers), CreateNodes(observers), Onboarding, capability,
            new EmbeddingModelGuard(Database, capability, NullLogger<EmbeddingModelGuard>.Instance), Log).RunAsync(directory.Path);
    }

    /// <summary>
    /// replaces a file of the guide directory, as a new version of the product would
    /// </summary>
    /// <param name="file">name of the file</param>
    /// <param name="text">new text of the file</param>
    public void Write(string file, string text) => File.WriteAllText(Path.Combine(directory.Path, file), text);

    /// <summary>
    /// loads the nodes of a name
    /// </summary>
    /// <param name="name">name of the node</param>
    /// <returns>nodes carrying the name</returns>
    public Task<Node[]> NodesNamed(string name) => Database.Load<Node>().Where(n => n.Name == name).ExecuteEntitiesAsync().ToArrayAsync().AsTask();

    /// <summary>
    /// loads all nodes
    /// </summary>
    /// <returns>every node of the database</returns>
    public Task<Node[]> AllNodes() => Database.Load<Node>().ExecuteEntitiesAsync().ToArrayAsync().AsTask();

    /// <summary>
    /// loads the record of the import
    /// </summary>
    /// <returns>metadata row, null when nothing was recorded</returns>
    public Task<Metadata> Record() => Database.Load<Metadata>().Where(m => m.Name == MetadataKeys.ImportedGuides).ExecuteEntityAsync();

    UnitOfWorkRunner Units(INodeChangeObserver[] observers) => new(Database, new ChangeHub(), observers);

    NodeService CreateNodes(INodeChangeObserver[] observers) => new(Database, new EmbeddingCapability(false), Units(observers));

    /// <inheritdoc />
    public void Dispose() {
        directory.Dispose();
        database.Dispose();
    }
}
