using System;
using System.Threading;
using System.Threading.Tasks;
using Backend.Extensions.Startup;
using Backend.Services.Auth;
using Backend.Services.Embeddings;
using Backend.Services.Users;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Backend.Init;

/// <summary>
/// emits startup warnings when the service is missing operational prerequisites
/// (no admin key, no admin email contact, no JWT authority)
/// </summary>
public class StartupWarningService : IHostedService {
    readonly IApiKeyService apiKeyService;
    readonly IUserService userService;
    readonly IEmbeddingCapability embeddingCapability;
    readonly IConfiguration configuration;
    readonly ILogger<StartupWarningService> logger;

    public StartupWarningService(
        IApiKeyService apiKeyService,
        IUserService userService,
        IEmbeddingCapability embeddingCapability,
        IConfiguration configuration,
        ILogger<StartupWarningService> logger) {
        this.apiKeyService = apiKeyService;
        this.userService = userService;
        this.embeddingCapability = embeddingCapability;
        this.configuration = configuration;
        this.logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken) {
        if (configuration.IsAuthEnabled() && !configuration.IsJwtAuthorityConfigured())
            logger.LogInformation("JWT authentication is off: Keycloak:Authority is not configured, only API keys are accepted");

        if (embeddingCapability.IsEnabled)
            logger.LogDebug("embedding step enabled — text-content uploads will call embedding() on Postgres");
        else
            logger.LogDebug("embedding step disabled (SQLite) — text-content uploads will skip embedding");

        try {
            if (!await apiKeyService.AnyAdminKeyExists())
                logger.LogWarning("no admin api key exists — no one can administer this instance until one is created via the create-admin CLI");

            if (!await userService.AnyAdminHasEmail())
                logger.LogWarning("no admin user has an email — there is no contact path if this instance needs to be reached out about");
        } catch (Exception ex) {
            // Startup warnings must never block startup
            logger.LogError(ex, "startup warning checks failed");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
