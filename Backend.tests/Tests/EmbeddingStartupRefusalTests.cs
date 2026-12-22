using Backend.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using NUnit.Framework;

namespace Backend.tests.Tests;

/// <summary>
/// pins that a host on a vector database refuses to start on an invalid producer setting
/// </summary>
[TestFixture, Parallelizable]
public class EmbeddingStartupRefusalTests {

    [Test, Parallelizable]
    [Description("A producer value nothing claims refuses the start of the host and names the value.")]
    public void StartAsync_ProducerNamedButUnclaimed_RefusesNamingValue() {
        using IHost host = new HostBuilder().ConfigureWebHost(web => web
            .UseTestServer()
            .ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?> {
                ["Auth:Enabled"] = "false",
                ["Database:Type"] = "PostgreSQL",
                ["Embedding:Producer"] = "Ollama"
            }))
            .UseDiVoid([])).Build();

        InvalidOperationException? refused = Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());

        Assert.That(refused!.Message, Is.EqualTo("Embedding:Producer 'Ollama' is not claimed by any embedding producer"));
    }
}
