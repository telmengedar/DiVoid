#nullable enable
using Backend.Services.Transactions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pooshit.Ocelot.Entities;

namespace Backend.tests.Fixtures;

/// <summary>
/// an authenticated service whose write slots a test can occupy
/// </summary>
public sealed class LimitedEnvironment : IDisposable {
    readonly DetachingClient client;

    LimitedEnvironment(NodeChangeFeedFixture graph, DetachingClient client, ActionSignal action) {
        Graph = graph;
        this.client = client;
        Action = action;
    }

    /// <summary>
    /// the running service and its graph
    /// </summary>
    public NodeChangeFeedFixture Graph { get; }

    /// <summary>
    /// reports how far the next controller action got
    /// </summary>
    public ActionSignal Action { get; }

    /// <summary>
    /// creates a fresh environment
    /// </summary>
    /// <returns>the environment</returns>
    public static async Task<LimitedEnvironment> CreateAsync() {
        DetachingClient client = null!;
        ActionSignal action = new();
        NodeChangeFeedFixture graph = await NodeChangeFeedFixture.CreateAsync(configureServices: services => {
            IEntityManager real = (IEntityManager)services.Single(descriptor => descriptor.ServiceType == typeof(IEntityManager)).ImplementationInstance!;
            services.RemoveAll<IEntityManager>();
            services.AddSingleton<IEntityManager>(new EntityManager(DetachingClient.Wrap(real.DBClient, out client)));
            services.Configure<MvcOptions>(options => options.Filters.Add(action));
        });
        return new(graph, client, action);
    }

    /// <summary>
    /// occupies every write slot of the service
    /// </summary>
    /// <returns>the held units</returns>
    public HeldUnits TakeAllSlots() => HeldUnits.Take(Graph.Host.Services.GetRequiredService<UnitOfWorkRunner>(), client);

    /// <inheritdoc />
    public void Dispose() => Graph.Dispose();
}
