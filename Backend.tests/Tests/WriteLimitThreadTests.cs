using Backend.Modules;
using Backend.Services.Transactions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.tests.Tests;

/// <summary>Checks the threads the service reserves for blocked writers.</summary>
[TestFixture, NonParallelizable]
public class WriteLimitThreadTests {

    [Test]
    [Description("The minimum of worker threads grows by the size of the write limit")]
    public void ConfigureServices_Called_RaisesMinimumThreadsByTheLimit() {
        ThreadPool.GetMinThreads(out int workers, out int completionPorts);
        Startup startup = new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["Database:Type"] = "Sqlite",
            ["Auth:Enabled"] = "false"
        }).Build(), Array.Empty<IServerModule>());

        startup.ConfigureServices(new ServiceCollection());
        ThreadPool.GetMinThreads(out int raised, out int unchanged);
        ThreadPool.SetMinThreads(workers, completionPorts);

        Assert.That(raised, Is.EqualTo(workers + UnitOfWorkRunner.ConcurrentUnits));
        Assert.That(unchanged, Is.EqualTo(completionPorts));
    }
}
