using Backend.Hosting;
using Backend.Modules;

namespace Backend.Host;

/// <summary>
/// entry point of the DiVoid service with the modules this distribution ships with
/// </summary>
public class Program {

    /// <summary>
    /// runs the CLI when the first argument is a verb, otherwise hosts the web service with the Local and PostgresFunction embedding modules and the Teams, Slack, Google Cloud alert and script request modules
    /// </summary>
    /// <param name="args">command line arguments</param>
    public static Task Main(string[] args) => ServiceHost.RunAsync(args, new LocalEmbeddingModule(), new PostgresFunctionEmbeddingModule(), new TeamsModule(), new SlackModule(), new GoogleCloudAlertsModule(), new ScriptRequestsModule());
}
