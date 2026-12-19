using System;
using System.Threading.Tasks;
using Backend.Cli;
using Backend.Extensions.Startup;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Hosting;

namespace Backend;

/// <summary>
/// entry point of the DiVoid backend service
/// </summary>
public class Program {

    /// <summary>
    /// runs the CLI when the first argument is a verb, otherwise hosts the web service
    /// </summary>
    /// <param name="args">command line arguments</param>
    public static async Task Main(string[] args) {
        bool isCli = args.Length > 0 && !args[0].StartsWith("--");

        if (isCli) {
            Environment.ExitCode = await CliDispatcher.RunAsync(args);
        } else {
            Host.CreateDefaultBuilder(args)
                .ConfigureAppConfiguration(configuration => configuration.AddSecretFiles(SecretFilesExtensions.SecretsDirectory))
                .ConfigureWebHostDefaults(webBuilder => {
                    webBuilder.UseStartup<Startup>()
                              .ConfigureKestrel((_, options) => {
                                  options.ListenAnyIP(80, o => {
                                      o.Protocols = HttpProtocols.Http1AndHttp2AndHttp3;
                                  });
                              });
                }).Build().Run();
        }
    }
}
