using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Backend.Models.Messages;
using Backend.Services.Messages;
using Backend.Services.Teams;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Pooshit.Json;
using Pooshit.Http.Paths;
using Pooshit.Ocelot.Entities;

namespace Backend.tests.Fixtures;

/// <summary>A real inbox and signed HTTP Teams transport with a captured native Connector.</summary>
public sealed class TeamsRoutingFixture : IDisposable {
    readonly RSA rsa = RSA.Create(2048);
    readonly RsaSecurityKey key;

    /// <summary>Creates the configured test host over the isolated database.</summary>
    /// <param name="database">The isolated persistence fixture.</param>
    /// <param name="overrides">The optional integration configuration overrides.</param>
    /// <param name="configureServices">Optional test-host service instrumentation.</param>
    /// <param name="preserveOutboundAuthentication">Whether the native SDK credential handler is retained.</param>
    public TeamsRoutingFixture(TeamsRoutingDatabase database, Dictionary<string, string?>? overrides = null,
        Action<IServiceCollection>? configureServices = null, bool preserveOutboundAuthentication = false) {
        Database = database;
        key = new RsaSecurityKey(rsa) { KeyId = "routing-keycloak" };
        Dictionary<string, string?> config = new();
        if (overrides != null)
            foreach (KeyValuePair<string, string?> item in overrides)
                config[item.Key] = item.Value;
        Host = new TeamsWebhookFixture(overrides: config, preserveOutboundAuthentication: preserveOutboundAuthentication, configureServices: services => {
            services.RemoveAll<IEntityManager>();
            services.AddSingleton(database.Entities);
            services.RemoveAll<IMessageService>();
            services.AddTransient<IMessageService>(provider => provider.GetRequiredService<MessageService>());
            services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options => {
                options.Configuration = new OpenIdConnectConfiguration { Issuer = "https://keycloak.invalid/realm" };
                options.Configuration.SigningKeys.Add(key);
            });
            configureServices?.Invoke(services);
        });
    }

    /// <summary>The isolated durable inbox.</summary>
    public TeamsRoutingDatabase Database { get; }

    /// <summary>The actual authenticated HTTP host and captured Connector.</summary>
    public TeamsWebhookFixture Host { get; }

    /// <summary>Creates a real DiVoid recipient credential.</summary>
    /// <param name="userId">The existing actor identifier.</param>
    /// <returns>The locally signed Keycloak-profile token.</returns>
    public string UserToken(long userId) => Host.Token(issuer: "https://keycloak.invalid/realm", audience: "divoid-tests",
        key: key, claims: [new Claim("userId", userId.ToString())]);

    /// <summary>Sends one explicit recipient reply through the public API.</summary>
    /// <param name="messageId">The original inbox identifier.</param>
    /// <param name="body">The explicit response text.</param>
    /// <param name="userId">The optional calling actor.</param>
    /// <returns>The public HTTP response.</returns>
    public Task<HttpResponseMessage> Reply(long messageId, string body = "reply text", long? userId = null) =>
        Host.Send(HttpMethod.Post, Rest.Path("api/messages", messageId, "reply"), UserToken(userId ?? Database.RecipientId),
            new StringContent(Json.WriteString(new MessageReplyBody { Body = body }), Encoding.UTF8, "application/json"));

    /// <summary>Reads the public recipient receipt.</summary>
    /// <param name="messageId">The original inbox identifier.</param>
    /// <param name="userId">The optional calling actor.</param>
    /// <returns>The public receipt response.</returns>
    public Task<HttpResponseMessage> Status(long messageId, long? userId = null) =>
        Host.Send(HttpMethod.Get, Rest.Path("api/messages", messageId, "reply"), UserToken(userId ?? Database.RecipientId));

    /// <summary>Attempts one saved logical message through the additive public resource.</summary>
    /// <param name="messageId">The original inbox identifier.</param>
    /// <param name="replyId">The saved logical-message key.</param>
    /// <param name="body">The immutable text for that key.</param>
    /// <param name="userId">The optional calling actor.</param>
    /// <returns>The public HTTP response.</returns>
    public Task<HttpResponseMessage> CreateReply(long messageId, Guid replyId, string body = "reply text", long? userId = null) =>
        Host.Send(HttpMethod.Post, Rest.Path("api/messages", messageId, "replies"), UserToken(userId ?? Database.RecipientId),
            new StringContent(Json.WriteString(new MessageReplyRequest { ReplyId = replyId.ToString("D"), Body = body }), Encoding.UTF8, "application/json"));

    /// <summary>Reads one saved logical receipt without creating a row.</summary>
    /// <param name="messageId">The original inbox identifier.</param>
    /// <param name="replyId">The saved logical-message key.</param>
    /// <param name="userId">The optional calling actor.</param>
    /// <returns>The public HTTP response.</returns>
    public Task<HttpResponseMessage> ReplyStatus(long messageId, Guid replyId, long? userId = null) =>
        Host.Send(HttpMethod.Get, Rest.Path("api/messages", messageId, "replies", replyId.ToString("D")), UserToken(userId ?? Database.RecipientId));

    /// <summary>Explicitly probes the original Connector conversation without a request body.</summary>
    /// <param name="messageId">The retained original inbox identifier.</param>
    /// <param name="userId">The optional calling actor.</param>
    /// <returns>The safe diagnostic response.</returns>
    public Task<HttpResponseMessage> Diagnose(long messageId, long? userId = null) =>
        Host.Send(HttpMethod.Post, Rest.Path("api/messages", messageId, "reply", "diagnosis"), UserToken(userId ?? Database.RecipientId));

    /// <summary>Runs one complete reconcile sweep of the deleted-message candidates, as the capture worker does step by step.</summary>
    /// <returns>The asynchronous sweep.</returns>
    public async Task ReconcileDeletedMessagesAsync() {
        using IServiceScope scope = Host.Services.CreateScope();
        ITeamsRetentionService teams = scope.ServiceProvider.GetRequiredService<ITeamsRetentionService>();
        long cursor = await teams.ReconcileDeletedMessagesAsync(0);
        for (int steps = 1; cursor != 0; ++steps) {
            Assert.That(steps, Is.LessThan(100), "the sweep does not return to the start");
            cursor = await teams.ReconcileDeletedMessagesAsync(cursor);
        }
    }

    /// <inheritdoc />
    public void Dispose() {
        Host.Dispose();
        rsa.Dispose();
    }
}
