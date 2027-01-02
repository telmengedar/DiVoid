using Backend.Services.NodeChanges;
using System;
using System.Text;
using System.Threading.Tasks;
using Backend.Extensions.Startup;
using Backend.Models.Auth;
using Backend.Models.Imports;
using Backend.Models.Users;
using Backend.Modules;
using Backend.Services.Auth;
using Backend.Services.ChangeStreams;
using Backend.Services.Embeddings;
using Backend.Services.Guides;
using Backend.Services.Imports;
using Backend.Services.Layout;
using Backend.Services.Nodes;
using Backend.Services.Onboarding;
using Backend.Services.Transactions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pooshit.AspNetCore.Services.Errors.Exceptions;
using Pooshit.Json;

namespace Backend.Cli;

/// <summary>
/// dispatches CLI verbs invoked when the binary is launched with arguments
/// </summary>
public static class CliDispatcher {
    const string MissingPepper = "missing_pepper: DIVOID_KEY_PEPPER is unset or shorter than 32 bytes";
    const string EnsureKeyUsage = "Usage: ensure-key --name <name> --permissions <p,p,...> --key-file <path> [--email <email>] [--generate-if-missing]";
    const string EnrollUsage = "Usage: enroll (--name <new name> | --user-id <id of existing user>) [--permissions <p,p,...>]";

    const string PrepareImportUsage = "Usage: prepare-import --first-new-id <number> --default-owner <user id> [--owner <old id>:<new id>]...";
    const string ImportPackageUsage = "Usage: import-package <folder> --release <checksum of release.json> [--check]";

    /// <summary>
    /// runs the CLI verb indicated by <paramref name="args"/>
    /// </summary>
    /// <param name="args">command-line arguments; first element is the verb</param>
    /// <param name="modules">modules the distribution ships with; only backfill-embeddings and import-guides register their services</param>
    /// <returns>process exit code of the verb</returns>
    public static Task<int> RunAsync(string[] args, params IServerModule[] modules) {
        string verb = args[0];
        switch (verb) {
            case "create-admin":
                return CreateAdminAsync(args[1..]);
            case "backfill-embeddings":
                return BackfillEmbeddingsAsync(args[1..], modules);
            case "layout-nodes":
                return LayoutNodesAsync();
            case "ensure-key":
                return EnsureKeyAsync(args[1..]);
            case "enroll":
                return EnrollAsync(args[1..]);
            case "import-guides":
                return ImportGuidesAsync(args[1..], modules);
            case "prepare-import":
                return PrepareImportAsync(args[1..]);
            case "import-package":
                return ImportPackageAsync(args[1..]);
            default:
                Console.Error.WriteLine($"Unknown verb '{verb}'. Supported verbs: create-admin, ensure-key, enroll, backfill-embeddings, layout-nodes, import-guides, prepare-import, import-package");
                return Task.FromResult(1);
        }
    }

    static Task<int> BackfillEmbeddingsAsync(string[] args, IServerModule[] modules) {
        long[] ids = null;
        bool longOnly = false;

        for (int i = 0; i < args.Length; i++) {
            switch (args[i]) {
                case "--ids" when i + 1 < args.Length && TryParseIds(args[i + 1], out long[] parsed):
                    ids = parsed;
                    i++;
                    break;
                case "--long-only":
                    longOnly = true;
                    break;
                default:
                    Console.Error.WriteLine($"error: unsupported or invalid argument '{args[i]}' for backfill-embeddings. Usage: backfill-embeddings [--ids <id,id,...>] [--long-only]");
                    return Task.FromResult(1);
            }
        }

        return RunJobAsync("backfill-embeddings",
            (services, configuration) => {
                services.AddEmbedding(configuration);
                foreach (IServerModule module in modules)
                    module.ConfigureServices(services, configuration);
                services.AddTransient<EmbeddingBackfillService>();
            },
            provider => provider.GetRequiredService<EmbeddingBackfillService>().RunAsync(ids, longOnly));
    }

    static bool TryParseIds(string value, out long[] ids) {
        string[] parts = value.Split(',', StringSplitOptions.TrimEntries);
        long[] parsed = new long[parts.Length];
        for (int i = 0; i < parts.Length; i++) {
            if (!long.TryParse(parts[i], out parsed[i])) {
                ids = null;
                return false;
            }
        }

        ids = parsed;
        return true;
    }

    static Task<int> ImportGuidesAsync(string[] args, IServerModule[] modules) {
        if (args.Length != 1) {
            Console.Error.WriteLine("error: Usage: import-guides <directory>");
            return Task.FromResult(1);
        }

        return RunJobAsync("import-guides",
            (services, configuration) => {
                services.AddEmbedding(configuration);
                foreach (IServerModule module in modules)
                    module.ConfigureServices(services, configuration);
                services.AddTransient<INodeService, NodeService>();
                services.AddTransient<IOnboardingService, OnboardingService>();
                services.AddTransient<GuideImportService>();
            },
            provider => provider.GetRequiredService<GuideImportService>().RunAsync(args[0]));
    }

    static Task<int> PrepareImportAsync(string[] args) {
        long? firstNewId = null;
        long? defaultOwner = null;
        List<OwnerMapping> owners = [];

        for (int i = 0; i < args.Length; i++) {
            switch (args[i]) {
                case "--first-new-id" when i + 1 < args.Length && long.TryParse(args[i + 1], out long first):
                    firstNewId = first;
                    i++;
                    break;
                case "--default-owner" when i + 1 < args.Length && long.TryParse(args[i + 1], out long owner):
                    defaultOwner = owner;
                    i++;
                    break;
                case "--owner" when i + 1 < args.Length && TryParseOwner(args[i + 1], out OwnerMapping mapping):
                    owners.Add(mapping);
                    i++;
                    break;
                default:
                    Console.Error.WriteLine($"error: usage: unsupported or incomplete argument at position {i + 1}. {PrepareImportUsage}");
                    return Task.FromResult(2);
            }
        }

        if (firstNewId == null || defaultOwner == null) {
            Console.Error.WriteLine($"error: usage: --first-new-id and --default-owner are required. {PrepareImportUsage}");
            return Task.FromResult(2);
        }

        ImportTargetMark mark = new() { FirstNewId = firstNewId.Value, DefaultOwner = defaultOwner.Value, Owners = [.. owners] };
        return RunImportVerbAsync("prepare-import",
            (services, _) => services.AddTransient<ImportTargetService>(),
            provider => provider.GetRequiredService<ImportTargetService>().RequireEmpty(),
            async provider => {
                await provider.GetRequiredService<ImportTargetService>().Prepare(mark);
                return 0;
            });
    }

    static Task<int> ImportPackageAsync(string[] args) {
        string folder = null;
        string release = null;
        bool check = false;

        for (int i = 0; i < args.Length; i++) {
            switch (args[i]) {
                case "--release" when i + 1 < args.Length:
                    release = args[++i];
                    break;
                case "--check":
                    check = true;
                    break;
                default:
                    if (folder != null || args[i].StartsWith("--")) {
                        Console.Error.WriteLine($"error: usage: unsupported or incomplete argument at position {i + 1}. {ImportPackageUsage}");
                        return Task.FromResult(2);
                    }

                    folder = args[i];
                    break;
            }
        }

        if (folder == null || release == null) {
            Console.Error.WriteLine($"error: usage: the folder and --release are required. {ImportPackageUsage}");
            return Task.FromResult(2);
        }

        return RunImportVerbAsync("import-package",
            (services, _) => {
                services.AddTransient<ImportTargetService>();
                services.AddTransient<PackageReader>();
                services.AddTransient<ImportMemory>();
                services.AddTransient<NodeImporter>();
                services.AddTransient<LinkImporter>();
                services.AddTransient<ImportService>();
            },
            provider => provider.GetRequiredService<ImportTargetService>().RequirePrepared(),
            async provider => {
                ImportReport report = await provider.GetRequiredService<ImportService>().Run(folder, release, check);
                Console.WriteLine(Json.WriteString(report, JsonOptions.RestApi));
                return report.NeedsAttention() ? 3 : 0;
            });
    }

    static bool TryParseOwner(string value, out OwnerMapping mapping) {
        string[] parts = value.Split(':');
        mapping = parts.Length == 2 && long.TryParse(parts[0], out long oldId) && long.TryParse(parts[1], out long newId)
            ? new OwnerMapping { OldId = oldId, NewId = newId }
            : null;
        return mapping != null;
    }

    /// <summary>
    /// runs an import verb, whose check sees the database before the schema step and whose output never holds database values
    /// </summary>
    /// <param name="verb">name of the verb for the log</param>
    /// <param name="register">adds the verb-specific registrations</param>
    /// <param name="check">refuses the database before anything is written to it</param>
    /// <param name="job">the verb's work; its result is the exit code</param>
    /// <returns>exit code of the verb, 2 if refused, 1 if it failed</returns>
    static Task<int> RunImportVerbAsync(string verb, Action<IServiceCollection, IConfiguration> register, Func<IServiceProvider, Task> check, Func<IServiceProvider, Task<int>> job) {
        async Task<int> Guarded(IServiceProvider provider, Func<Task<int>> work) {
            ILogger logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("CliDispatcher");

            try {
                return await work();
            } catch (ArgumentException ex) when (ex.Data[ImportError.Subject] == null) {
                return Refuse(logger, verb, ex.Message);
            } catch (Exception ex) {
                string error = ImportError.Describe(ex);
                Console.Error.WriteLine($"error: {error}");
                logger.LogError("event=cli.{Verb} exitCode=1 error={Error}", verb, error);
                return 1;
            }
        }

        return RunWithContainerAsync(register,
            provider => Guarded(provider, async () => {
                int code = await job(provider);
                provider.GetRequiredService<ILoggerFactory>().CreateLogger("CliDispatcher").LogInformation("event=cli.{Verb} exitCode={ExitCode}", verb, code);
                return code;
            }),
            provider => Guarded(provider, async () => {
                await check(provider);
                return 0;
            }),
            ImportError.Describe);
    }

    static Task<int> LayoutNodesAsync() {
        return RunJobAsync("layout-nodes",
            (services, _) => {
                services.AddSingleton<IEmbeddingCapability>(new EmbeddingCapability(false));
                services.AddTransient<INodeService, NodeService>();
                services.AddTransient<LayoutNodesService>();
            },
            provider => provider.GetRequiredService<LayoutNodesService>().RunAsync());
    }

    /// <summary>
    /// runs a verb which has no result of its own and turns its outcome into the exit code
    /// </summary>
    /// <param name="verb">name of the verb for the log</param>
    /// <param name="register">adds the verb-specific registrations</param>
    /// <param name="job">the verb's work</param>
    /// <returns>exit code of the verb, 1 if the work failed</returns>
    static Task<int> RunJobAsync(string verb, Action<IServiceCollection, IConfiguration> register, Func<IServiceProvider, Task> job) {
        return RunWithContainerAsync(register, async provider => {
            ILogger logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("CliDispatcher");

            try {
                await job(provider);
                logger.LogInformation("event=cli.{Verb} exitCode=0", verb);
                return 0;
            } catch (Exception ex) {
                Console.Error.WriteLine($"error: {ex.Message}");
                logger.LogError(ex, "event=cli.{Verb} exitCode=1", verb);
                return 1;
            }
        });
    }


    static Task<int> CreateAdminAsync(string[] args) {
        string name = null;
        string email = null;

        for (int i = 0; i < args.Length; i++) {
            switch (args[i]) {
                case "--name" when i + 1 < args.Length:
                    name = args[++i];
                    break;
                case "--email" when i + 1 < args.Length:
                    email = args[++i];
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(name)) {
            Console.Error.WriteLine("error: --name is required for create-admin");
            return Task.FromResult(1);
        }

        return RunWithContainerAsync(
            (services, _) => {
                services.AddTransient<IKeyGenerator, KeyGenerator>();
                services.AddTransient<IApiKeyService, ApiKeyService>();
            },
            async provider => {
                ILogger logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("CliDispatcher");

                try {
                    IApiKeyService apiKeyService = provider.GetRequiredService<IApiKeyService>();

                    ApiKeyDetails key = await apiKeyService.CreateUserWithKey(name, email, ["admin", "write", "read"]);

                    logger.LogInformation("event=cli.create-admin userId={UserId} keyId={KeyId} exitCode=0", key.UserId, key.KeyId);

                    Console.WriteLine($"Admin user created:  id={key.UserId} name={name}");
                    Console.WriteLine($"Admin key created:   id={key.Id} keyId={key.KeyId}");
                    Console.WriteLine($"Key (store now — unrecoverable): {key.PlaintextKey}");
                    return 0;
                } catch (MissingPepperException ex) {
                    Console.Error.WriteLine($"error: {ex.Message}");
                    logger.LogError("event=cli.create-admin exitCode=1 reason=missing_pepper");
                    return 1;
                } catch (Exception ex) {
                    Console.Error.WriteLine($"error: {ex.Message}");
                    logger.LogError(ex, "event=cli.create-admin exitCode=1");
                    return 1;
                }
            });
    }


    static Task<int> EnsureKeyAsync(string[] args) {
        string name = null;
        string email = null;
        string permissions = null;
        string keyFile = null;
        bool generate = false;

        for (int i = 0; i < args.Length; i++) {
            switch (args[i]) {
                case "--name" when i + 1 < args.Length:
                    name = args[++i];
                    break;
                case "--email" when i + 1 < args.Length:
                    email = args[++i];
                    break;
                case "--permissions" when i + 1 < args.Length:
                    permissions = args[++i];
                    break;
                case "--key-file" when i + 1 < args.Length:
                    keyFile = args[++i];
                    break;
                case "--generate-if-missing":
                    generate = true;
                    break;
                default:
                    Console.Error.WriteLine($"error: usage: unsupported or incomplete argument at position {i + 1}. {EnsureKeyUsage}");
                    return Task.FromResult(2);
            }
        }

        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(permissions) || string.IsNullOrWhiteSpace(keyFile)) {
            Console.Error.WriteLine($"error: usage: --name, --permissions and --key-file are required. {EnsureKeyUsage}");
            return Task.FromResult(2);
        }

        return RunWithContainerAsync(
            AddKeyServicesWithPepper,
            async provider => {
                ILogger logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("CliDispatcher");

                try {
                    IApiKeyService apiKeyService = provider.GetRequiredService<IApiKeyService>();
                    string fullKey = ReadKeyFile(keyFile, generate, apiKeyService);

                    EnsureKeyReceipt receipt = await apiKeyService.EnsureKey(name, email, permissions.Split(',', StringSplitOptions.TrimEntries), fullKey);

                    logger.LogInformation("event=cli.ensure-key outcome={Outcome} userId={UserId} keyId={KeyId} exitCode=0", receipt.Outcome, receipt.UserId, receipt.KeyId);
                    Console.WriteLine(Json.WriteString(receipt, JsonOptions.RestApi));
                    return 0;
                } catch (MissingPepperException) {
                    return Refuse(logger, "ensure-key", MissingPepper);
                } catch (ArgumentException ex) {
                    return Refuse(logger, "ensure-key", ex.Message);
                } catch (Exception ex) {
                    Console.Error.WriteLine($"error: {ex.Message}");
                    logger.LogError(ex, "event=cli.ensure-key exitCode=1");
                    return 1;
                }
            });
    }

    static Task<int> EnrollAsync(string[] args) {
        EnrollmentParameters enrollment = new();

        for (int i = 0; i < args.Length; i++) {
            switch (args[i]) {
                case "--name" when i + 1 < args.Length:
                    enrollment.Name = args[++i];
                    break;
                case "--user-id" when i + 1 < args.Length && long.TryParse(args[i + 1], out long userId):
                    enrollment.UserId = userId;
                    i++;
                    break;
                case "--permissions" when i + 1 < args.Length:
                    enrollment.Permissions = args[++i].Split(',', StringSplitOptions.TrimEntries);
                    break;
                default:
                    Console.Error.WriteLine($"error: usage: unsupported or incomplete argument at position {i + 1}. {EnrollUsage}");
                    return Task.FromResult(2);
            }
        }

        return RunWithContainerAsync(
            AddKeyServicesWithPepper,
            async provider => {
                ILogger logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("CliDispatcher");

                try {
                    EnrollmentDetails details = await provider.GetRequiredService<IApiKeyService>().CreateEnrollment(enrollment, null, true);

                    logger.LogInformation("event=cli.enroll apiKeyId={ApiKeyId} userId={UserId} exitCode=0", details.ApiKeyId, details.UserId);
                    Console.WriteLine(Json.WriteString(details, JsonOptions.RestApi));
                    return 0;
                } catch (MissingPepperException) {
                    return Refuse(logger, "enroll", MissingPepper);
                } catch (Exception ex) when (ex is ArgumentException or NotFoundException<User>) {
                    return Refuse(logger, "enroll", ex.Message);
                } catch (Exception ex) {
                    Console.Error.WriteLine($"error: {ex.Message}");
                    logger.LogError(ex, "event=cli.enroll exitCode=1");
                    return 1;
                }
            });
    }

    static void AddKeyServicesWithPepper(IServiceCollection services, IConfiguration configuration) {
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddConfiguration(configuration)
            .AddInMemoryCollection([new("Auth:Enabled", "true")])
            .Build());
        services.AddTransient<IKeyGenerator, KeyGenerator>();
        services.AddTransient<IApiKeyService, ApiKeyService>();
    }

    static int Refuse(ILogger logger, string verb, string reason) {
        Console.Error.WriteLine($"error: {reason}");
        logger.LogWarning("event=cli.{Verb} outcome=refused reason={Reason} exitCode=2", verb, reason);
        return 2;
    }

    static string ReadKeyFile(string path, bool generate, IApiKeyService apiKeyService) {
        if (!File.Exists(path)) {
            if (!generate)
                throw new ArgumentException("key_file_missing: the key file does not exist and --generate-if-missing is not set");
            PublishKeyFile(path, apiKeyService.GenerateFullKey());
        }

        string content = Encoding.ASCII.GetString(File.ReadAllBytes(path));
        string key = content.EndsWith('\n') ? content[..^1] : content;
        if (!ApiKeyFormat.Matches(key))
            throw new ArgumentException("key_file_invalid: the key file must hold 12 characters of [A-Z0-9], a dot and 24 characters of [A-Z0-9], optionally followed by one LF");
        return key;
    }

    static void PublishKeyFile(string path, string fullKey) {
        string temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        FileStreamOptions options = new() { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        FileStream stream = new(temporary, options);
        try {
            using (stream) {
                stream.Write(Encoding.ASCII.GetBytes(fullKey + "\n"));
                stream.Flush(true);
            }

            File.Move(temporary, path);
        } catch (IOException) when (File.Exists(path)) {
        } finally {
            File.Delete(temporary);
        }
    }

    /// <summary>
    /// builds the verb container, initialises the schema and runs <paramref name="job"/> before the provider scope closes
    /// </summary>
    /// <param name="register">adds the verb-specific registrations</param>
    /// <param name="job">the verb's work; its result is the exit code</param>
    /// <param name="beforeSchema">runs before the schema step; any result but 0 ends the verb with that exit code</param>
    /// <param name="describeSchemaError">text printed for a failed schema step instead of the message of the error</param>
    /// <returns>exit code of the verb, 1 if the schema could not be initialised</returns>
    static async Task<int> RunWithContainerAsync(Action<IServiceCollection, IConfiguration> register, Func<IServiceProvider, Task<int>> job, Func<IServiceProvider, Task<int>> beforeSchema = null, Func<Exception, string> describeSchemaError = null) {
        IServiceCollection services = new ServiceCollection();
        services.AddSingleton<ChangeHub>();
        services.AddTransient<INodeChangeObserver, NodeHookNotifier>();
        services.AddSingleton<UnitOfWorkRunner>();

        IConfiguration configuration = new ConfigurationBuilder()
            .AddJsonFile("appsettings.json", optional: true)
            .AddEnvironmentVariables()
            .AddSecretFiles(SecretFilesExtensions.SecretsDirectory)
            .Build();

        services.AddSingleton(configuration);
        services.AddLogging(b => b.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace).SetMinimumLevel(LogLevel.Information));
        services.ConfigureDatabaseService(configuration);
        register(services, configuration);

        await using ServiceProvider provider = services.BuildServiceProvider();

        if (beforeSchema != null) {
            int refused = await beforeSchema(provider);
            if (refused != 0)
                return refused;
        }

        Init.DatabaseModelService schemaSvc = new(provider.GetRequiredService<Pooshit.Ocelot.Entities.IEntityManager>(), provider.GetRequiredService<ILogger<Init.DatabaseModelService>>(), [], configuration);
        try {
            await schemaSvc.StartAsync(default);
        } catch (Exception ex) {
            Console.Error.WriteLine($"error: failed to initialise database schema: {describeSchemaError?.Invoke(ex) ?? ex.Message}");
            return 1;
        }

        return await job(provider);
    }
}
