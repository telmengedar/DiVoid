using Backend.Cli;
using Backend.Extensions.Startup;
using Backend.Modules;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Backend.Hosting;

/// <summary>
/// start routine shared by every distribution of the service
/// </summary>
public static class ServiceHost {

    /// <summary>
    /// runs the CLI when the first argument is a verb, otherwise hosts the web service with the given modules
    /// </summary>
    /// <param name="args">command line arguments</param>
    /// <param name="modules">modules the distribution ships with; the CLI registers their services for the backfill-embeddings and import-guides verbs only</param>
    /// <returns>task which completes when the service stopped</returns>
    public static async Task RunAsync(string[] args, params IServerModule[] modules) {
        bool isCli = args.Length > 0 && !args[0].StartsWith("--");

        if (isCli) {
            Environment.ExitCode = await CliDispatcher.RunAsync(args, modules);
        } else {
            Host.CreateDefaultBuilder(args)
                .ConfigureAppConfiguration(configuration => configuration.AddSecretFiles(SecretFilesExtensions.SecretsDirectory))
                .ConfigureWebHostDefaults(webBuilder => {
                    webBuilder.UseDiVoid(modules)
                              .ConfigureKestrel((_, options) => {
                                  options.ListenAnyIP(80, o => {
                                      o.Protocols = HttpProtocols.Http1AndHttp2AndHttp3;
                                  });
                              });
                }).Build().Run();
        }
    }

    /// <summary>
    /// configures the service startup of the web host with the given modules
    /// </summary>
    /// <param name="builder">web host to configure</param>
    /// <param name="modules">modules to compose into the service</param>
    /// <returns>the web host for fluent behavior</returns>
    public static IWebHostBuilder UseDiVoid(this IWebHostBuilder builder, IServerModule[] modules) =>
        builder.UseStartup(context => new Startup(context.Configuration, modules));
}
