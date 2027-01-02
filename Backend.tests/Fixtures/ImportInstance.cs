using Backend.Init;
using Backend.Models;
using Backend.Models.Nodes;
using Backend.Models.Users;
using Backend.Services.ChangeStreams;
using Backend.Services.Embeddings;
using Backend.Services.Nodes;
using Backend.Services.Transactions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Info;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Fixtures;

/// <summary>
/// database of its own which the import commands of the built executable run against
/// </summary>
public sealed class ImportInstance : IDisposable {
    readonly TemporaryDirectory directory = new();
    readonly EmbeddingPostgresDatabase? postgres;

    /// <summary>
    /// creates the database without any schema
    /// </summary>
    /// <param name="backend">database product</param>
    public ImportInstance(ImportBackend backend = ImportBackend.Sqlite) {
        if (backend == ImportBackend.Postgres) {
            postgres = new();
            Entities = postgres.Entities;
        }
        else Entities = new EntityManager(ClientFactory.Create(() => new SqliteConnection($"Data Source={DatabaseFile};Pooling=False"), new SQLiteInfo(), false, true));
    }

    /// <summary>
    /// access to the database
    /// </summary>
    public IEntityManager Entities { get; }

    /// <summary>
    /// file of the SQLite database
    /// </summary>
    public string DatabaseFile => Path.Combine(directory.Path, "divoid.db3");

    /// <summary>
    /// creates the schema as a start of the service does
    /// </summary>
    public Task CreateSchema() => new DatabaseModelService(Entities, NullLogger<DatabaseModelService>.Instance, [], new ConfigurationBuilder().Build()).StartAsync(CancellationToken.None);

    /// <summary>
    /// creates the schema and an enabled user
    /// </summary>
    /// <param name="name">name of the user</param>
    /// <returns>id of the user</returns>
    public async Task<long> AddUser(string name) {
        await CreateSchema();
        return await Entities.Insert<User>()
                             .Columns(u => u.Name, u => u.Enabled, u => u.CreatedAt)
                             .Values(name, true, DateTime.UtcNow)
                             .ReturnID()
                             .ExecuteAsync();
    }

    /// <summary>
    /// creates a node the way a request does
    /// </summary>
    /// <param name="name">name of the node</param>
    /// <returns>id of the new node</returns>
    public async Task<long> CreateNode(string name) {
        UnitOfWorkRunner units = new(Entities, new ChangeHub(), []);
        NodeService nodes = new(Entities, new EmbeddingCapability(false), units);
        return (await nodes.CreateNode(new NodeDetails { Type = "note", Name = name }, 0)).Id!.Value;
    }

    /// <summary>
    /// value of the metadata row with a name, null when there is none
    /// </summary>
    /// <param name="name">name of the fact</param>
    /// <returns>the stored value</returns>
    public async Task<string?> Fact(string name) => (await Entities.Load<Metadata>().Where(m => m.Name == name).ExecuteEntityAsync())?.Value;

    /// <summary>
    /// number of nodes
    /// </summary>
    /// <returns>rows of the node table</returns>
    public Task<long> CountNodes() => Entities.Load<Node>(DB.Count()).ExecuteScalarAsync<long>();

    /// <summary>
    /// runs the built executable against this database
    /// </summary>
    /// <param name="arguments">verb and its arguments</param>
    /// <returns>exit code and captured output</returns>
    public Task<CliResult> Run(params string[] arguments) => CliProcess.RunAsync(arguments, environment => {
        if (postgres == null) {
            environment["Database__Type"] = "Sqlite";
            environment["Database__Source"] = DatabaseFile;
            return;
        }

        NpgsqlConnectionStringBuilder target = new(postgres.ConnectionString);
        environment["Database__Type"] = "Postgres";
        environment["Database__Host"] = target.Host;
        environment["Database__Port"] = target.Port.ToString();
        environment["Database__Instance"] = target.Database;
        environment["Database__User"] = target.Username;
        environment["Database__Password"] = target.Password;
    });

    /// <inheritdoc />
    public void Dispose() {
        postgres?.Dispose();
        directory.Dispose();
    }
}
