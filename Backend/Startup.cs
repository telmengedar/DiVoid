using Backend.Services.NodeChanges;
using System.Linq;
using System.Security.Claims;
using Backend.Auth;
using Backend.Errors;
using Backend.Errors.Exceptions;
using Backend.Extensions.Startup;
using Backend.Formatters;
using Backend.Init;
using Backend.Modules;
using Backend.Services.Auth;
using Backend.Services.ChangeStreams;
using Backend.Services.ChannelBindings;
using Backend.Services.Embeddings;
using Backend.Services.Messages;
using Backend.Services.Nodes;
using Backend.Services.Onboarding;
using Backend.Services.Settings;
using Backend.Services.Users;
using Backend.Services.Organizations;
using Backend.Services.Transactions;
using Backend.Binder;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.Tokens;
using Pooshit.AspNetCore.Services.Errors.Handlers;
using Pooshit.AspNetCore.Services.Extensions;
using Pooshit.AspNetCore.Services.Formatters;
using Pooshit.AspNetCore.Services.Loggers;
using Pooshit.AspNetCore.Services.Middleware;

namespace Backend;

/// <summary>
/// service startup: registers the pipeline, authentication and services
/// </summary>
public class Startup
{
    readonly IServerModule[] modules;

    /// <summary>
    /// creates a new <see cref="Startup"/>
    /// </summary>
    /// <param name="configuration">access to configuration</param>
    /// <param name="modules">modules composed into the service</param>
    public Startup(IConfiguration configuration, IServerModule[] modules)
    {
        Configuration = configuration;
        this.modules = modules;
    }

    /// <summary>
    /// service configuration
    /// </summary>
    protected IConfiguration Configuration { get; }

    bool AuthEnabled => Configuration.IsAuthEnabled();

    /// <summary>
    /// method used to configure mvc
    /// </summary>
    /// <param name="options">options to modify</param>
    void ConfigureMvc(MvcOptions options)
    {
        options.OutputFormatters.Insert(0, new JsonOutputFormatter());
        options.OutputFormatters.Insert(0, new JsonStreamOutputFormatter());
    }

    /// <summary>
    /// configures services known to web api
    /// </summary>
    /// <param name="services">service collection to add services to</param>
    public void ConfigureServices(IServiceCollection services)
    {
        ReserveThreadsForWrites();
        services.AddErrorHandlers();
        // Override the built-in PropertyNotFoundHandler (which maps to 404) and add
        // NotSupportedExceptionHandler; both map PATCH-input errors to HTTP 400.
        // PathQueryParseExceptionHandler maps path-query syntax errors to HTTP 400.
        // Registered after AddErrorHandlers() so they take precedence in the collection.
        services.AddTransient<IErrorHandler, PropertyNotFoundExceptionHandler>();
        services.AddTransient<IErrorHandler, NotSupportedExceptionHandler>();
        services.AddTransient<IErrorHandler, PathQueryParseExceptionHandler>();
        services.AddTransient<IErrorHandler, SemanticSearchUnavailableExceptionHandler>();
        services.AddTransient<IErrorHandler, UnknownFieldExceptionHandler>();
        // ArgumentExceptionHandler maps ArgumentException to HTTP 400.
        services.AddTransient<IErrorHandler, ArgumentExceptionHandler>();
        // AuthenticationFailedExceptionHandler and AuthorizationFailedExceptionHandler map
        // auth pipeline exceptions to the canonical { code, text } shape at 401/403.
        services.AddTransient<IErrorHandler, AuthenticationFailedExceptionHandler>();
        services.AddTransient<IErrorHandler, AuthenticationUnavailableExceptionHandler>();
        services.AddTransient<IErrorHandler, ChangeStreamExceptionHandler>();
        services.AddTransient<IErrorHandler, AuthorizationFailedExceptionHandler>();
        services.AddTransient<IErrorHandler, MessageReplyExceptionHandler>();
        services.AddTransient<IErrorHandler, CallerGoneExceptionHandler>();
        services.AddTransient<IErrorHandler, DatabaseBusyExceptionHandler>();
        services.AddTransient<IErrorHandler, UnhandledExceptionHandler>();
        services.AddLogging(options =>
        {
            options.ClearProviders();
            options.AddProvider(new JsonLoggerProvider());
        });

        services.ConfigureMvc(ConfigureMvc);
        services.AddOptions<MvcOptions>().Configure<ILogger<StrictJsonInputFormatter>>((options, logger) =>
            options.InputFormatters.Insert(0, new StrictJsonInputFormatter(logger) { RequireBody = true }));
        services.AddControllers(o =>
        {
            o.ModelBinderProviders.Insert(0, new ArrayParameterBinderProvider());
        });

        services.AddDivoidCors(Configuration);
        services.ConfigureDatabaseService(Configuration);

        services.AddEmbedding(Configuration);

        services.AddSingleton<UnverifiedCallerGate>();
        services.AddSingleton<ChangeHub>();
        services.AddHostedService(provider => provider.GetRequiredService<ChangeHub>());
        services.AddTransient<INodeChangeObserver, NodeHookNotifier>();
        services.AddSingleton<UnitOfWorkRunner>();
        services.AddTransient<IChannelRecipientBinding, ChannelRecipientBinding>();
        services.AddTransient<INodeService, NodeService>();
        services.AddTransient<IOnboardingService, OnboardingService>();
        services.AddTransient<ISettingStore, SettingStore>();
        services.AddTransient<IKeyGenerator, KeyGenerator>();
        services.AddTransient<IUserService, UserService>();
        services.AddTransient<IOrganizationService, OrganizationService>();
        services.AddTransient<IApiKeyService, ApiKeyService>();
        services.AddTransient<MessageService>();
        services.AddTransient<IMessageService>(provider => provider.GetRequiredService<MessageService>());
        services.AddSingleton<IAuthorizationHandler, PermissionAuthorizationHandler>();

        if (AuthEnabled) {
            // Fail-closed: Keycloak:Audience must be set when auth is enabled.
            // An empty audience would cause the JwtBearer handler to accept tokens
            // intended for other Keycloak clients.
            string audience = Configuration["Keycloak:Audience"] ?? "";
            if (string.IsNullOrWhiteSpace(audience))
                throw new MissingAudienceException(
                    "Keycloak:Audience is empty. The service will not start with Auth:Enabled=true without a configured audience. " +
                    "Set Keycloak:Audience to whatever value appears in the aud claim of a real access token issued by the DiVoid client (literal string \"DiVoid\" for this realm/client) in the environment-specific appsettings override.");

            string authority = Configuration["Keycloak:Authority"];
            bool jwtEnabled = Configuration.IsJwtAuthorityConfigured();
            bool requireHttpsMetadata = Configuration.GetValue("Keycloak:RequireHttpsMetadata", false);

            // PolicyScheme acts as a single entry point for the authentication pipeline.
            // It inspects the inbound bearer token shape and forwards to exactly one scheme:
            //   - 3-dot-separated base64url (compact JWT) → JwtBearer
            //   - anything else (API-key format "<keyId>.<secret>", missing, or malformed) → ApiKey
            // This means only one scheme ever runs per request, eliminating the "ApiKey was
            // forbidden" log noise that the previous multi-scheme-per-policy arrangement caused
            // (the framework called ForbidAsync on every scheme listed in a policy, not just the
            // one that authenticated the request).
            const string CombinedScheme = DiVoidBearer.SchemeName;

            AuthenticationBuilder authentication = services.AddAuthentication(CombinedScheme)
            .AddPolicyScheme(CombinedScheme, "JWT or ApiKey bearer", o => {
                o.ForwardDefaultSelector = ctx => {
                    string authHeader = ctx.Request.Headers.Authorization.ToString();
                    if (string.IsNullOrEmpty(authHeader) ||
                        !authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                        return ApiKeyAuthenticationHandler.SchemeName; // no/non-Bearer header → ApiKey produces clean 401
                    string token = authHeader.Substring("Bearer ".Length).Trim();
                    // Count dots: a compact JWT serialisation has exactly 2 (header.payload.signature).
                    int dotCount = 0;
                    foreach (char c in token) if (c == '.') dotCount++;
                    return dotCount == 2 && jwtEnabled
                        ? JwtBearerDefaults.AuthenticationScheme
                        : ApiKeyAuthenticationHandler.SchemeName;
                };
            });
            if (jwtEnabled)
                authentication.AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, options => {
                    options.Authority = authority;
                    options.RequireHttpsMetadata = requireHttpsMetadata;
                    options.TokenValidationParameters = new TokenValidationParameters {
                        ValidateIssuer = true,
                        ValidIssuer = authority,
                        ValidateAudience = true,
                        ValidAudience = audience,
                        ValidateLifetime = true,
                        ClockSkew = TimeSpan.FromMinutes(2),
                        ValidateIssuerSigningKey = true,
                        RequireSignedTokens = true,
                        RequireExpirationTime = true
                    };
                    options.Events = new JwtBearerEvents {
                        OnTokenValidated = ctx => {
                            ctx.Principal.AddIdentity(new ClaimsIdentity(DiVoidBearer.ValidatedJwtIdentityType));
                            return Task.CompletedTask;
                        },
                        OnChallenge = ctx => {
                            ctx.HandleResponse();
                            string authHdr = ctx.Request.Headers["Authorization"].ToString();
                            string detail;
                            if (string.IsNullOrEmpty(authHdr)) {
                                detail = "Authorization header missing";
                            } else if (!authHdr.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) {
                                detail = "Authorization header must use Bearer scheme";
                            } else {
                                detail = ctx.AuthenticateFailure != null
                                    ? MapJwtFailureToDetail(ctx.AuthenticateFailure)
                                    : "JWT could not be parsed";
                            }
                            throw new AuthenticationFailedException(detail);
                        },
                        OnForbidden = ctx => {
                            string detail = ExtractRequiredPermission(ctx.HttpContext);
                            throw new AuthorizationFailedException(detail);
                        }
                    };
                });
            authentication.AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(
                ApiKeyAuthenticationHandler.SchemeName, null);
            authentication.AddScheme<AuthenticationSchemeOptions, ApiKeyBasicAuthenticationHandler>(
                ApiKeyBasicAuthenticationHandler.BasicSchemeName, null);

            services.AddTransient<IClaimsTransformation, KeycloakClaimsTransformation>();

            services.AddAuthorization(options => {
                // Apart from "alert", policies carry no explicit scheme list: the PolicyScheme (DiVoidBearer) is the
                // default authenticate scheme and dispatches to exactly one sub-scheme per request.
                // Listing individual schemes here would cause the framework to ForbidAsync each
                // listed scheme on a 403, producing spurious "ApiKey was forbidden" log lines.
                options.AddPolicy("admin", p => p.AddRequirements(new PermissionRequirement("admin")));
                options.AddPolicy("write",  p => p.AddRequirements(new PermissionRequirement("write")));
                options.AddPolicy("read",   p => p.AddRequirements(new PermissionRequirement("read")));
                options.AddPolicy("enroll", p => p.AddRequirements(new PermissionRequirement("enroll")));

                options.AddPolicy("alert",  p => p.AddAuthenticationSchemes(ApiKeyBasicAuthenticationHandler.BasicSchemeName)
                    .AddRequirements(new PermissionRequirement("alert")));

                AuthorizationPolicy signedIn = new AuthorizationPolicyBuilder()
                    .RequireAuthenticatedUser()
                    .RequireAssertion(context => !context.User.HasClaim("permission", "alert"))
                    .Build();
                options.DefaultPolicy = signedIn;
                options.FallbackPolicy = signedIn;
            });
        } else {
            services.AddAuthorization(options => {
                options.AddPolicy("admin", p => p.RequireAssertion(_ => true));
                options.AddPolicy("write",  p => p.RequireAssertion(_ => true));
                options.AddPolicy("read",   p => p.RequireAssertion(_ => true));
                options.AddPolicy("enroll", p => p.RequireAssertion(_ => true));
                // No fallback - all endpoints open when auth is disabled
            });
        }

        services.AddHostedService<DatabaseModelService>();
        services.AddHostedService<ChangeListener>();
        foreach (IServerModule module in modules) {
            services.AddSingleton<IServerModule>(module);
            module.ConfigureServices(services, Configuration);
        }
        services.AddHostedService<EmbeddingModelGuardService>();
        services.AddHostedService<StartupWarningService>();
    }

    static void ReserveThreadsForWrites() {
        ThreadPool.GetMinThreads(out int workers, out int completionPorts);
        ThreadPool.SetMinThreads(workers + UnitOfWorkRunner.ConcurrentUnits, completionPorts);
    }

    static string ExtractRequiredPermission(HttpContext context) {
        Microsoft.AspNetCore.Http.Endpoint endpoint = context.GetEndpoint();
        if (endpoint != null) {
            IAuthorizeData[] authorizeData = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().ToArray();
            if (authorizeData.Length > 0) {
                string policyName = authorizeData[0].Policy;
                if (!string.IsNullOrEmpty(policyName))
                    return $"Caller lacks required permission '{policyName}'";
            }
        }
        return "Caller lacks required permission";
    }

    static string MapJwtFailureToDetail(Exception ex) => ex switch {
        Microsoft.IdentityModel.Tokens.SecurityTokenExpiredException             => "JWT has expired",
        Microsoft.IdentityModel.Tokens.SecurityTokenInvalidAudienceException     => "JWT audience is not accepted by this service",
        Microsoft.IdentityModel.Tokens.SecurityTokenInvalidIssuerException       => "JWT issuer is not accepted by this service",
        Microsoft.IdentityModel.Tokens.SecurityTokenSignatureKeyNotFoundException => "JWT signature could not be verified",
        Microsoft.IdentityModel.Tokens.SecurityTokenInvalidSignatureException    => "JWT signature could not be verified",
        _                                                                         => "JWT could not be parsed"
    };

    /// <summary>
    /// configures service pipeline
    /// </summary>
    /// <param name="app">app to add middlewares to</param>
    /// <param name="env">environment information</param>
    public void Configure(IApplicationBuilder app, IWebHostEnvironment env)
    {
        app.UseRouting();
        app.UseMiddleware<ErrorHandlerMiddleware>();
        app.UseMiddleware<UnstorableTextMiddleware>();
        app.UseDivoidCors();

        if (AuthEnabled)
            app.UseWhen(context => context.GetEndpoint()?.Metadata.GetMetadata<SelfAuthenticatingAttribute>() == null,
                branch => branch.UseAuthentication());
        app.UseAuthorization();

        app.UseEndpoints(endpoints =>
        {
            endpoints.MapControllers();
            foreach (IServerModule module in modules)
                module.MapEndpoints(endpoints, Configuration);
        });
    }
}
