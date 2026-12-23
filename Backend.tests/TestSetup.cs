using System.Collections.Generic;
using System.Net;
using Backend.Hosting;
using Backend.Modules;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Pooshit.Http;

namespace Backend.tests;

/// <summary>
/// Shared setup helpers for HTTP integration tests.
/// </summary>
public static class TestSetup
{
    /// <summary>
    /// base URL that matches the <see cref="WebApplicationFactory{TEntryPoint}"/> test server address
    /// </summary>
    public const string BaseUrl = "http://localhost";

    /// <summary>
    /// creates a <see cref="WebApplicationFactory{TEntryPoint}"/> configured for integration testing:
    /// auth disabled, in-memory SQLite database, no external dependencies
    /// </summary>
    /// <param name="dbSuffix">optional suffix to distinguish database instances across fixtures</param>
    /// <param name="databasePath">optional database file, overriding the path derived from <paramref name="dbSuffix"/></param>
    /// <param name="configureServices">optional replacement of registrations after the application registered its own</param>
    /// <param name="configuration">optional settings applied after the defaults, overriding them</param>
    /// <returns>configured factory ready for <see cref="HttpServiceFor{TProgram}"/></returns>
    public static WebApplicationFactory<Program> CreateTestFactory(string? dbSuffix = null, string? databasePath = null, Action<IServiceCollection>? configureServices = null, IReadOnlyDictionary<string, string?>? configuration = null)
        => CreateTestFactory<Program>(dbSuffix, databasePath, configureServices, configuration);

    /// <summary>
    /// creates a <see cref="WebApplicationFactory{TEntryPoint}"/> of the given entry point configured for integration testing:
    /// auth disabled, in-memory SQLite database, no external dependencies
    /// </summary>
    /// <typeparam name="TProgram">entry point of the distribution under test</typeparam>
    /// <param name="dbSuffix">optional suffix to distinguish database instances across fixtures</param>
    /// <param name="databasePath">optional database file, overriding the path derived from <paramref name="dbSuffix"/></param>
    /// <param name="configureServices">optional replacement of registrations after the application registered its own</param>
    /// <param name="configuration">optional settings applied after the defaults, overriding them</param>
    /// <returns>configured factory ready for <see cref="HttpServiceFor{TProgram}"/></returns>
    public static WebApplicationFactory<TProgram> CreateTestFactory<TProgram>(string? dbSuffix = null, string? databasePath = null, Action<IServiceCollection>? configureServices = null, IReadOnlyDictionary<string, string?>? configuration = null)
        where TProgram : class
    {
        string dbName = databasePath ?? TestRunDirectory.DatabasePath($"divoid_http_test_{dbSuffix ?? Guid.NewGuid().ToString("N")}");
        return new WebApplicationFactory<TProgram>().WithWebHostBuilder(builder => {
            builder.ConfigureAppConfiguration((_, config) => {
                config.AddInMemoryCollection(new Dictionary<string, string?> {
                    ["Auth:Enabled"] = "false",
                    ["Database:Type"] = "Sqlite",
                    ["Database:Source"] = dbName
                });
                if (configuration != null)
                    config.AddInMemoryCollection(configuration);
            });
            if (configureServices != null)
                builder.ConfigureTestServices(configureServices);
        });
    }

    /// <summary>
    /// creates a test server host which composes the given modules and no entry point:
    /// in-memory SQLite database, no external dependencies
    /// </summary>
    /// <param name="modules">modules composed into the application</param>
    /// <param name="configureServices">replacement of registrations after the application registered its own</param>
    /// <param name="configuration">settings applied after the defaults, overriding them</param>
    /// <returns>host which the caller starts and disposes</returns>
    public static IHost CreateTestHost(IServerModule[] modules, Action<IServiceCollection> configureServices, IReadOnlyDictionary<string, string?> configuration)
        => CreateHost(web => web.UseTestServer(), modules, configureServices, configuration);

    /// <summary>
    /// creates a host on a real Kestrel server listening on a free loopback port, which composes the given modules and no entry point:
    /// the configuration names the SQLite database file, no external dependencies
    /// </summary>
    /// <param name="modules">modules composed into the application</param>
    /// <param name="configureServices">replacement of registrations after the application registered its own</param>
    /// <param name="configuration">settings applied after the defaults, overriding them</param>
    /// <returns>host which the caller starts and disposes</returns>
    public static IHost CreateKestrelHost(IServerModule[] modules, Action<IServiceCollection> configureServices, IReadOnlyDictionary<string, string?> configuration)
        => CreateHost(web => web.UseKestrel(options => options.Listen(IPAddress.Loopback, 0)), modules, configureServices, configuration);

    static IHost CreateHost(Action<IWebHostBuilder> server, IServerModule[] modules, Action<IServiceCollection> configureServices, IReadOnlyDictionary<string, string?> configuration)
        => new HostBuilder().ConfigureWebHost(web => {
            server(web);
            web.ConfigureAppConfiguration((_, config) => {
                config.AddInMemoryCollection(new Dictionary<string, string?> {
                    ["Database:Type"] = "Sqlite",
                    ["Database:Source"] = ":memory:"
                });
                config.AddInMemoryCollection(configuration);
            })
            .UseDiVoid(modules)
            .ConfigureTestServices(configureServices);
        }).Build();

    /// <summary>
    /// wraps the test server's <see cref="System.Net.Http.HttpMessageHandler"/> in an
    /// <see cref="IHttpService"/> so tests use the Pooshit.Http contract rather than raw
    /// <see cref="System.Net.Http.HttpClient"/>
    /// </summary>
    /// <param name="factory">the configured test factory</param>
    /// <returns><see cref="IHttpService"/> bound to the loopback test server</returns>
    public static IHttpService HttpServiceFor<TProgram>(WebApplicationFactory<TProgram> factory) where TProgram : class
        => new HttpService(factory.Server.CreateHandler());
}
