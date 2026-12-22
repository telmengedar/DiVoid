using System.Threading.Tasks;
using Backend.Hosting;

namespace Backend;

/// <summary>
/// entry point of the DiVoid backend service without modules
/// </summary>
public class Program {

    /// <summary>
    /// runs the CLI when the first argument is a verb, otherwise hosts the web service
    /// </summary>
    /// <param name="args">command line arguments</param>
    public static Task Main(string[] args) => ServiceHost.RunAsync(args);
}
