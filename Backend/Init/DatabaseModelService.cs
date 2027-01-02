using Backend.Models;
using Backend.Modules;
using Backend.Models.Organizations;
using Backend.Models.Auth;
using Backend.Models.Imports;
using Backend.Models.Messages;
using Backend.Models.Nodes;
using Backend.Models.Users;
using Microsoft.Extensions.Logging;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Schemas;

namespace Backend.Init;

/// <summary>
/// initializes database models
/// </summary>
public class DatabaseModelService : IHostedService {
    readonly IEntityManager database;
    readonly ILogger<DatabaseModelService> logger;
    readonly IEnumerable<IServerModule> modules;
    readonly IConfiguration configuration;

    /// <summary>
    /// creates a new <see cref="DatabaseModelService"/>
    /// </summary>
    /// <param name="database">access to database</param>
    /// <param name="logger">access to logging</param>
    /// <param name="modules">modules which contribute tables after the core tables</param>
    /// <param name="configuration">application configuration handed to the modules</param>
    public DatabaseModelService(IEntityManager database, ILogger<DatabaseModelService> logger, IEnumerable<IServerModule> modules, IConfiguration configuration) {
        this.database = database;
        this.logger = logger;
        this.modules = modules;
        this.configuration = configuration;
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken) {
        if (database.DBClient == null)
            return;

        await new PgvectorBootstrap(database.DBClient, logger).EnsureAsync();

        ISchemaService schemaService = new SchemaService(database.DBClient);
        using Transaction transaction = database.Transaction();
        await SchemaLock.AcquireAsync(database, transaction);

        await schemaService.CreateOrUpdateSchema<ApiKey>(transaction);
        await schemaService.CreateOrUpdateSchema<Organization>(transaction);
        await schemaService.CreateOrUpdateSchema<User>(transaction);
        await schemaService.CreateOrUpdateSchema<Node>(transaction);
        await schemaService.CreateOrUpdateSchema<NodeHook>(transaction);
        await schemaService.CreateOrUpdateSchema<NodeLink>(transaction);
        await schemaService.CreateOrUpdateSchema<NodeType>(transaction);
        await schemaService.CreateOrUpdateSchema<Message>(transaction);
        await schemaService.CreateOrUpdateSchema<Metadata>(transaction);
        await schemaService.CreateOrUpdateSchema<ImportedNode>(transaction);
        await schemaService.CreateOrUpdateSchema<ImportedLink>(transaction);
        foreach (IServerModule module in modules)
            await module.CreateSchemaAsync(schemaService, transaction, configuration);

        DateTime backfillNow = DateTime.UtcNow;
        await database.Update<Node>()
                      .Set(n => n.Created == backfillNow, n => n.LastUpdate == backfillNow)
                      .Where(n => n.Created == DateTime.MinValue)
                      .ExecuteAsync(transaction);

        transaction.Commit();
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) {
        return Task.CompletedTask;
    }
}
