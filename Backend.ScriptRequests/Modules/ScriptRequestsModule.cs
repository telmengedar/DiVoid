using System.Runtime.Versioning;
using Backend.Extensions.Startup;
using Backend.Models.ScriptRequests;
using Backend.Services.ScriptRequests;
using Backend.Services.Settings;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pooshit.Http;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Schemas;

namespace Backend.Modules;

/// <summary>Attaches script requests: an agent asks to run a known script, to send a free change or to read or change a database, a person decides.</summary>
public sealed class ScriptRequestsModule(IScriptRunner runner, GitHubAddresses addresses) : IServerModule {
    bool? canSwitchUser;
    bool? readsMountedSecrets;

    /// <summary>Attaches script requests whose scripts run as child processes and reach github.com.</summary>
    public ScriptRequestsModule() : this(new ProcessScriptRunner(new ScriptLimits()), new GitHubAddresses()) { }

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration) {
        ScriptRequestOptions options = Options(configuration);
        if (Unavailable(configuration, options) != null)
            return;

        services.AddMvcCore().AddApplicationPart(typeof(ScriptRequestsModule).Assembly);
        services.AddSingleton(options);
        services.AddSingleton(new ScriptCatalog(Path.Combine(AppContext.BaseDirectory, "scripts")));
        services.TryAddSingleton(TimeProvider.System);
        services.AddTransient<ScriptRepositoriesSetting>();
        services.AddTransient<Setting>(provider => provider.GetRequiredService<ScriptRepositoriesSetting>());
        services.AddSingleton<ScriptCheckQuota>();
        services.AddTransient<IScriptRequestService, ScriptRequestService>();
        services.AddSingleton(runner);
        services.AddHttpClient(GitHubApp.ClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
            .RemoveAllLoggers();
        services.AddKeyedSingleton<IHttpService>(GitHubApp.ClientName, (provider, _) =>
            new HttpService(provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(GitHubApp.ClientName)));
        services.AddSingleton<IGitHubApp>(provider =>
            new GitHubApp(options, addresses, provider.GetRequiredKeyedService<IHttpService>(GitHubApp.ClientName)));
        services.AddHttpClient(ScriptCallRunner.ClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
            .AddHttpMessageHandler(() => new CancellableCallHandler())
            .RemoveAllLoggers();
        services.AddSingleton(new CallLimits());
        services.AddSingleton<IScriptCallRunner>(provider => new ScriptCallRunner(
            new HttpService(provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(ScriptCallRunner.ClientName)) {
                Timeout = Timeout.InfiniteTimeSpan
            }, provider.GetRequiredService<CallLimits>(), provider.GetRequiredService<ILogger<ScriptCallRunner>>()));
        services.AddSingleton(new QueryLimits());
        services.AddSingleton<IScriptQueryRunner, ScriptQueryRunner>();
        services.AddSingleton(provider => new ScriptAccessList(options, configuration,
            provider.GetRequiredService<ScriptCatalog>(), provider.GetRequiredService<ILogger<ScriptAccessList>>()));
        services.AddSingleton<ScriptRunHost>();
        services.AddSingleton<IScriptRunHost>(provider => provider.GetRequiredService<ScriptRunHost>());
        services.AddHostedService(provider => provider.GetRequiredService<ScriptRunHost>());
        services.AddHostedService<ScriptRequestExpiry>();
    }

    /// <inheritdoc />
    public Task CreateSchemaAsync(ISchemaService schemas, Transaction transaction, IConfiguration configuration) {
        if (Unavailable(configuration, Options(configuration)) == null)
            CloseOwnFiles(configuration);
        return schemas.CreateOrUpdateSchema<ScriptRequest>(transaction);
    }

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints, IConfiguration configuration) {
        string reason = Unavailable(configuration, Options(configuration));
        if (reason != null)
            endpoints.ServiceProvider.GetRequiredService<ILogger<ScriptRequestsModule>>()
                .LogInformation("event=script-requests.off reason={Reason}", reason);
        else
            endpoints.ServiceProvider.GetRequiredService<ScriptAccessList>();
    }

    static ScriptRequestOptions Options(IConfiguration configuration) =>
        configuration.GetSection("Scripts").Get<ScriptRequestOptions>() ?? new ScriptRequestOptions();

    static void CloseOwnFiles(IConfiguration configuration) {
        if (OperatingSystem.IsWindows())
            return;

        Close(AppContext.BaseDirectory);
        string database = configuration["Database:Source"];
        if (configuration["Database:Type"] == "Sqlite" && File.Exists(database))
            Close(database);
    }

    [UnsupportedOSPlatform("windows")]
    static void Close(string path) => File.SetUnixFileMode(path,
        File.GetUnixFileMode(path) & ~(UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute));

    string Unavailable(IConfiguration configuration, ScriptRequestOptions options) {
        if (!configuration.IsAuthEnabled())
            return "authentication_disabled";
        if (!configuration.IsJwtAuthorityConfigured())
            return "no_browser_login";
        if (options.Releasers.All(id => id <= 0))
            return "release_list_empty";
        if (!(canSwitchUser ??= runner.CanSwitchUser()))
            return "no_script_user";
        return (readsMountedSecrets ??= runner.ReadsMountedSecrets()) ? "mounted_secret_readable" : null;
    }
}
