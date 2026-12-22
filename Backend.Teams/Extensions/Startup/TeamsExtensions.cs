using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Backend.Auth;
using Backend.Models.Teams;
using System.Text;
using Pooshit.Json;
using Pooshit.Http;
using Backend.Services.Teams;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Routing;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Identity.Abstractions;
using Microsoft.Identity.Web;
using Microsoft.Extensions.Http;
using Microsoft.Teams.Apps;
using Microsoft.Teams.Apps.Clients;
using Microsoft.Teams.Apps.Schema;
using Microsoft.Teams.Core;
using Microsoft.Teams.Core.Hosting;
using Microsoft.Teams.Core.Schema;

namespace Backend.Extensions.Startup;

/// <summary>Registers the isolated public Azure Teams activity webhook.</summary>
public static class TeamsExtensions {
    const string Scheme = "TeamsBot";
    const string LegacyCredentialTenant = "botframework.com";
    const string CredentialInstance = "https://login.microsoftonline.com/";
    const string Issuer = "https://api.botframework.com";
    const string Metadata = "https://login.botframework.com/v1/.well-known/openid-configuration";
    const int MaximumBodyBytes = 256 * 1024;
    static readonly object endorsement = new();

    /// <summary>Registers Teams authentication and SDK clients.</summary>
    /// <param name="services">The application service registrations.</param>
    /// <param name="configuration">The integration configuration.</param>
    /// <returns>The application service registrations.</returns>
    public static IServiceCollection AddTeamsWebhook(this IServiceCollection services, IConfiguration configuration) {
        services.AddAuthorization(options => options.AddPolicy("TeamsMessages", policy => policy.RequireAssertion(_ => true)));
        services.AddTransient<TeamsAttachmentCaptureService>();
        services.AddHttpClient("TeamsFileTokens").RemoveAllLoggers();
        services.AddSingleton<TeamsFileTokenHttpClientFactory>();
        services.AddSingleton<TeamsFileTokenService>();
        ValidateConfiguration(configuration);
        AllowedTenants(configuration);
        string clientId = configuration["AzureAd:ClientId"];
        string credentialTenant = ResolveCredentialTenant(configuration);
        services.AddAuthentication().AddJwtBearer(Scheme, options => {
            options.MetadataAddress = Metadata;
            options.MapInboundClaims = false;
            options.TokenValidationParameters = new TokenValidationParameters {
                AuthenticationType = Scheme,
                ValidateIssuer = true,
                ValidIssuer = Issuer,
                ValidateAudience = true,
                ValidAudience = clientId,
                IgnoreTrailingSlashWhenValidatingAudience = false,
                ValidateLifetime = true,
                RequireExpirationTime = true,
                RequireSignedTokens = true,
                ValidateIssuerSigningKey = true,
                ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                ClockSkew = TimeSpan.FromMinutes(2)
            };
            options.Events = new JwtBearerEvents {
                OnTokenValidated = async context => {
                    Microsoft.IdentityModel.Protocols.OpenIdConnect.OpenIdConnectConfiguration keys =
                        await context.Options.ConfigurationManager.GetConfigurationAsync(context.HttpContext.RequestAborted);
                    SecurityKey signingKey = context.SecurityToken.SigningKey;
                    JsonWebKey key = keys.JsonWebKeySet?.Keys.FirstOrDefault(candidate =>
                        candidate.Kid == signingKey.KeyId &&
                        candidate.ComputeJwkThumbprint().SequenceEqual(signingKey.ComputeJwkThumbprint()));
                    context.HttpContext.Items[endorsement] = key != null &&
                        key.AdditionalData.TryGetValue("endorsements", out object endorsements) &&
                        endorsements is JsonElement { ValueKind: JsonValueKind.Array } values &&
                        values.EnumerateArray().Any(value =>
                            value.ValueKind == JsonValueKind.String && value.GetString() == "msteams");
                }
            };
        });
        services.AddAuthorization(options => options.AddPolicy(Scheme, policy =>
            policy.AddAuthenticationSchemes(Scheme).RequireAuthenticatedUser()));
        services.AddHttpContextAccessor();
        services.AddLogging(logging => logging.AddFilter("Microsoft.Teams", LogLevel.None));
        BotConfig botConfig = BotConfig.Resolve(services);
        services.EnsureMsalServices(botConfig);
        services.AddBotClient<ConversationClient>(nameof(ConversationClient), botConfig);
        services.AddTransient<TeamsSendObservationHandler>();
        services.AddHttpClient(nameof(ConversationClient)).AddHttpMessageHandler<TeamsSendObservationHandler>().RemoveAllLoggers();
        services.AddBotHttpClient("TeamsConnectorDiagnosis", botConfig);
        services.AddHttpClient("TeamsConnectorDiagnosis", client => client.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
            .RemoveAllLoggers();
        services.AddBotHttpClient("TeamsAttachmentInline", botConfig);
        services.AddHttpClient("TeamsAttachmentInline", client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(TeamsAttachmentNetwork.CreateHandler).RemoveAllLoggers();
        services.AddHttpClient("TeamsAttachmentFile", client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(TeamsAttachmentNetwork.CreateHandler).RemoveAllLoggers();
        services.AddHttpClient("TeamsFileUpload", client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(TeamsAttachmentNetwork.CreateHandler).RemoveAllLoggers();
        services.AddTransient<TeamsRequestCancellationHandler>();
        foreach (string name in new[] { "TeamsAttachmentInline", "TeamsAttachmentFile", "TeamsFileUpload" }) {
            services.Configure<HttpClientFactoryOptions>(name, options => options.HttpMessageHandlerBuilderActions.Add(builder =>
                builder.AdditionalHandlers.Insert(0, builder.Services.GetRequiredService<TeamsRequestCancellationHandler>())));
            services.AddKeyedSingleton<IHttpService>(name, (provider, _) =>
                new HttpService(provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(name)) {
                    Timeout = Timeout.InfiniteTimeSpan
                });
        }
        services.AddBotClient<UserTokenClient>(nameof(UserTokenClient), botConfig);
        services.AddBotHttpClient(nameof(ApiClient), botConfig);
        services.AddTeamsApiClient(nameof(ApiClient));
        services.AddAuthentication().AddMicrosoftIdentityWebApi(_ => { }, options => {
            options.ClientId = clientId;
            options.Instance = CredentialInstance;
            options.TenantId = credentialTenant;
            options.Authority = string.Empty;
        }, jwtBearerScheme: "AzureAd");
        services.PostConfigure<MicrosoftIdentityApplicationOptions>("AzureAd", options => {
            options.Instance = CredentialInstance;
            options.TenantId = credentialTenant;
            options.Authority = string.Empty;
        });
        services.AddSingleton(new TeamsBotApplicationOptions {
            AppId = clientId,
            ProcessActivityTimeout = TimeSpan.FromSeconds(15)
        });
        services.AddSingleton<TeamsSetupBot>();
        return services;
    }

    static void ValidateConfiguration(IConfiguration configuration) {
        HashSet<string> allowed = new(StringComparer.OrdinalIgnoreCase) {
            "AzureAd:TenantId", "AzureAd:ClientId", "AzureAd:Instance",
            "AzureAd:DangerouslyAllowUnauthenticatedRequests",
            "AzureAd:ClientCredentials:0:SourceType", "AzureAd:ClientCredentials:0:ClientSecret",
            "BotFramework:OpenIdMetadataUrl", "BotFramework:BotTokenIssuer", "BotFramework:GraphBaseUrl"
        };
        foreach (KeyValuePair<string, string> setting in configuration.AsEnumerable().Where(setting =>
            setting.Value != null && (setting.Key.StartsWith("AzureAd:", StringComparison.OrdinalIgnoreCase) ||
                setting.Key.StartsWith("BotFramework:", StringComparison.OrdinalIgnoreCase))))
            if (!allowed.Contains(setting.Key))
                throw new InvalidOperationException($"Teams does not support configuration field {setting.Key}.");
        if (!Guid.TryParse(configuration["AzureAd:ClientId"], out Guid id) || id == Guid.Empty)
            throw new InvalidOperationException("AzureAd:ClientId must be a nonempty GUID when Teams is enabled.");
        IConfigurationSection[] credentials = configuration.GetSection("AzureAd:ClientCredentials").GetChildren().ToArray();
        if (credentials.Length != 1 || credentials[0]["SourceType"] != "ClientSecret" ||
            string.IsNullOrWhiteSpace(credentials[0]["ClientSecret"]))
            throw new InvalidOperationException("Teams requires one AzureAd:ClientCredentials ClientSecret credential.");
        ResolveCredentialTenant(configuration);
        foreach ((string field, string expected) in new[] {
            ("AzureAd:Instance", CredentialInstance),
            ("BotFramework:OpenIdMetadataUrl", Metadata),
            ("BotFramework:BotTokenIssuer", Issuer),
            ("BotFramework:GraphBaseUrl", "https://graph.microsoft.com")
        })
            if (configuration[field] is string value && value != expected)
                throw new InvalidOperationException($"Teams does not support overriding {field} for this public Azure profile.");
        foreach (string field in new[] { "AzureAd:DangerouslyAllowUnauthenticatedRequests", "Teams:DangerouslyAllowUnauthenticatedRequests" })
            if (configuration[field] is string value && (!bool.TryParse(value, out bool bypass) || bypass))
                throw new InvalidOperationException("Teams authentication cannot be disabled.");
    }

    internal static string ResolveCredentialTenant(IConfiguration configuration) {
        string tenant = configuration["AzureAd:TenantId"];
        if (tenant == null || tenant == LegacyCredentialTenant)
            return LegacyCredentialTenant;
        if (Guid.TryParse(tenant, out Guid id) && id != Guid.Empty)
            return id.ToString("D");
        throw new InvalidOperationException("AzureAd:TenantId must be a nonempty hosting tenant GUID or botframework.com when Teams is enabled.");
    }

    internal static HashSet<Guid> AllowedTenants(IConfiguration configuration) {
        IConfigurationSection section = configuration.GetSection("Teams:AllowedTenantIds");
        if (section.Value != null)
            throw new InvalidOperationException("Teams:AllowedTenantIds must be an array of tenant GUIDs.");
        HashSet<Guid> tenants = new();
        foreach (IConfigurationSection entry in section.GetChildren()) {
            if (!Guid.TryParse(entry.Value, out Guid tenant) || tenant == Guid.Empty)
                throw new InvalidOperationException("Teams:AllowedTenantIds entries must be nonempty tenant GUIDs.");
            tenants.Add(tenant);
        }
        return tenants;
    }

    /// <summary>Maps the Teams activity endpoint.</summary>
    /// <param name="endpoints">The application endpoint registrations.</param>
    /// <param name="configuration">The integration configuration.</param>
    public static void MapTeamsWebhook(this IEndpointRouteBuilder endpoints, IConfiguration configuration) {
        HashSet<Guid> tenants = AllowedTenants(configuration);
        endpoints.MapPost("/api/teams/messages", (Func<HttpContext, Task<IResult>>)(context =>
            DispatchAsync(context, tenants))).RequireAuthorization("TeamsMessages").WithMetadata(new SelfAuthenticatingAttribute())
            .Produces<TeamsSendReceipt>(200).Produces(400).Produces(401).Produces(403).Produces(404)
            .Produces(409).Produces(413).Produces(501).Produces(502).Produces(503);
    }

    static async Task<IResult> DispatchAsync(HttpContext context, HashSet<Guid> tenants) {
        AuthenticateResult bot = await context.AuthenticateAsync(Scheme);
        IAuthenticationSchemeProvider schemes = context.RequestServices.GetRequiredService<IAuthenticationSchemeProvider>();
        AuthenticateResult caller = await schemes.GetSchemeAsync(DiVoidBearer.SchemeName) == null
            ? AuthenticateResult.NoResult() : await context.AuthenticateAsync(DiVoidBearer.SchemeName);
        if (bot.Succeeded && caller.Succeeded)
            return Results.StatusCode(403);
        if (bot.Succeeded) {
            context.User = bot.Principal;
            return await ProcessAsync(context, tenants);
        }
        if (!caller.Succeeded) {
            await context.ChallengeAsync(Scheme);
            return Results.Empty;
        }
        context.User = caller.Principal;
        AuthorizationResult write = await context.RequestServices.GetRequiredService<IAuthorizationService>()
            .AuthorizeAsync(caller.Principal, "write");
        if (!write.Succeeded) {
            await context.ForbidAsync(DiVoidBearer.SchemeName);
            return Results.Empty;
        }
        ITeamsSendService sends = context.RequestServices.GetRequiredService<ITeamsSendService>();
        await sends.AuthorizeSendAsync(context.User.GetDivoidUserId());
        TeamsSendRequest request = ReadSendRequest(await ReadBody(context));
        try {
            return Results.Ok(request?.Format == "file"
                ? await context.RequestServices.GetRequiredService<ITeamsFileTransferService>().SendFileAsync(context.User.GetDivoidUserId(), request, context.RequestAborted)
                : await sends.SendAsync(context.User.GetDivoidUserId(), request, context.RequestAborted));
        } catch (Exception exception) when (exception is JsonException or FormatException or ArgumentException) {
            throw InvalidSendBody();
        }
    }

    static TeamsSendRequest ReadSendRequest(byte[] data) {
        if (data == null)
            throw InvalidSendBody();
        try {
            return Json.Read<TeamsSendRequest>(new UTF8Encoding(false, true).GetString(data));
        } catch (Exception) {
            throw InvalidSendBody();
        }
    }

    static Backend.Errors.Exceptions.MessageReplyException InvalidSendBody() =>
        new(System.Net.HttpStatusCode.BadRequest, "invalid-body", "The Teams send body is invalid.");

    static async Task<byte[]> ReadBody(HttpContext context) {
        if (context.Request.ContentLength > MaximumBodyBytes)
            return null;
        using MemoryStream body = new();
        byte[] buffer = new byte[8192];
        int read;
        while ((read = await context.Request.Body.ReadAsync(buffer, context.RequestAborted)) != 0) {
            if (body.Length + read > MaximumBodyBytes)
                return null;
            await body.WriteAsync(buffer.AsMemory(0, read), context.RequestAborted);
        }
        return body.ToArray();
    }

    static async Task<IResult> ProcessAsync(HttpContext context, HashSet<Guid> tenants) {
        if (!context.Items.TryGetValue(endorsement, out object endorsed) || endorsed is not true)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        byte[] body = await ReadBody(context);
        if (body == null)
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        TeamsActivity activity;
        Dictionary<string, object> fields;
        string typeName;
        try {
            string json = new UTF8Encoding(false, true).GetString(body);
            int depth = 0;
            bool quoted = false;
            bool escaped = false;
            foreach (char character in json) {
                if (escaped) { escaped = false; continue; }
                if (quoted && character == '\\') { escaped = true; continue; }
                if (character == '"') quoted = !quoted;
                if (!quoted && character is '{' or '[' && ++depth > 64)
                    return Results.BadRequest();
                if (!quoted && character is '}' or ']') --depth;
            }
            fields = Json.Read<Dictionary<string, object>>(json);
            if (fields == null || !fields.TryGetValue("type", out object type) || type is not string text || string.IsNullOrWhiteSpace(text))
                return Results.BadRequest();
            typeName = text;
            Dictionary<string, object> envelope = new() { ["type"] = "event" };
            foreach (string field in new[] { "channelId", "serviceUrl" })
                envelope[field] = fields.GetValueOrDefault(field);
            if (fields.GetValueOrDefault("channelData") is Dictionary<string, object> channelData)
                envelope["channelData"] = new Dictionary<string, object> { ["tenant"] = channelData.GetValueOrDefault("tenant") };
            if (fields.GetValueOrDefault("conversation") is Dictionary<string, object> conversation)
                envelope["conversation"] = new Dictionary<string, object> { ["tenantId"] = conversation.GetValueOrDefault("tenantId") };
            activity = TeamsActivity.FromActivity(CoreActivity.FromJsonString(Json.WriteString(envelope)));
            activity.Type = typeName;
        } catch (Exception exception) when (exception is JsonException or FormatException or ArgumentException or InvalidOperationException) {
            return Results.BadRequest();
        }
        if (activity.ChannelId != "msteams" ||
            !Guid.TryParse(activity.ChannelData?.Tenant?.Id, out Guid activityTenant) || activityTenant == Guid.Empty ||
            (tenants.Count > 0 && !tenants.Contains(activityTenant)) ||
            (activity.Conversation?.TenantId is string conversationTenant &&
                (!Guid.TryParse(conversationTenant, out Guid parsedTenant) || parsedTenant != activityTenant)))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        Uri serviceUrl = activity.ServiceUrl;
        string[] claims = context.User.Claims.Where(claim => claim.Type is "serviceUrl" or "serviceurl")
            .Select(claim => claim.Value).ToArray();
        if (serviceUrl == null || !serviceUrl.IsAbsoluteUri || serviceUrl.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(serviceUrl.UserInfo) || !string.IsNullOrEmpty(serviceUrl.Query) ||
            !string.IsNullOrEmpty(serviceUrl.Fragment) || claims.Length == 0 ||
            claims.Any(claim => string.IsNullOrWhiteSpace(claim) || claim != serviceUrl.OriginalString))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        try {
            activity = TeamsActivity.FromActivity(CoreActivity.FromJsonString(new UTF8Encoding(false, true).GetString(body)));
            activity.Properties.Remove("divoidUninterpreted");
        } catch (Exception exception) when (exception is JsonException or FormatException or ArgumentException or InvalidOperationException) {
            activity.Properties["divoidUninterpreted"] = true;
        }
        ITeamsIngestService ingest = context.RequestServices.GetRequiredService<ITeamsIngestService>();
        if (typeName == "invoke" && fields.GetValueOrDefault("name") as string == "fileConsent/invoke")
            return Results.StatusCode(await context.RequestServices.GetRequiredService<ITeamsFileTransferService>().ReceiveFileConsentAsync(activity, body, context.RequestAborted));
        if (activity is ConversationUpdateActivity lifecycle) {
            if (!string.IsNullOrWhiteSpace(activity.Recipient?.Id)) {
                await ingest.ObserveLifecycleAsync(lifecycle, context.RequestAborted, body);
                return Results.Ok();
            }
        }
        if (activity.Type == "message" && activity is MessageActivity message &&
            !string.IsNullOrWhiteSpace(activity.Id) && !string.IsNullOrWhiteSpace(activity.Conversation?.Id) &&
            !string.IsNullOrWhiteSpace(activity.From?.Id) && !string.IsNullOrWhiteSpace(activity.Recipient?.Id) &&
            activity.From.Id != activity.Recipient.Id && activity.From.BotId != context.RequestServices.GetRequiredService<TeamsRoutingOptions>().BotAppId)
            await ingest.ReceiveAsync(message, context.RequestAborted, body);
        else
            await ingest.ObserveActivityAsync(activity, body, activity.Type == "invoke" ? 501 : 200, context.RequestAborted);
        return Results.StatusCode(activity.Type == "invoke" ? StatusCodes.Status501NotImplemented : StatusCodes.Status200OK);
    }
}
