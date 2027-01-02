using System.Net;
using System.Text;
using Backend.Models.Auth;
using Backend.Models.Teams;
using Backend.Services.Auth;
using Backend.Services.Teams;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.AspNetCore.Hosting;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Json;

namespace Backend.tests.Fixtures;

/// <summary>A purpose-separated real Startup approval host with isolated native persistence.</summary>
public sealed class TeamsApprovalFixture : IDisposable {
    /// <summary>The native transport fixture.</summary>
    public TeamsRoutingFixture Routing { get; private set; } = null!;

    /// <summary>The isolated persistence.</summary>
    public TeamsRoutingDatabase Database { get; private set; } = null!;

    /// <summary>The registrar's synthetic API credential.</summary>
    public ApiKeyDetails Registrar { get; private set; } = null!;

    /// <summary>The verifier's synthetic API credential.</summary>
    public ApiKeyDetails Verifier { get; private set; } = null!;

    /// <summary>The handler's synthetic API credential.</summary>
    public ApiKeyDetails Handler { get; private set; } = null!;

    /// <summary>The same-user unpinned key.</summary>
    public ApiKeyDetails WrongKey { get; private set; } = null!;

    /// <summary>The controlled approval clock.</summary>
    public TeamsApprovalClock Clock { get; } = new();

    /// <summary>The public private-resource root.</summary>
    public const string Root = "i1/teams/approval-requests";

    /// <summary>The configured binding values used only by the fixture.</summary>
    public Dictionary<string, string?> Configuration { get; private set; } = new();

    /// <summary>The request-body read observer.</summary>
    public TeamsApprovalProbe Probe { get; } = new();

    /// <summary>The protected-store SQL observer.</summary>
    public TeamsApprovalStoreProbe StoreProbe { get; private set; } = null!;

    /// <summary>Creates qualified synthetic principals and a personal target through native ingress.</summary>
    /// <param name="postgres">Whether to use the disposable PostgreSQL server.</param>
    /// <returns>The initialized fixture.</returns>
    public static async Task<TeamsApprovalFixture> Create(bool postgres = false) {
        TeamsApprovalFixture result = new() { Database = await TeamsRoutingDatabase.CreateAsync(postgres) };
        try {
            using (TeamsRoutingFixture bootstrap = new(result.Database)) {
                IApiKeyService keys = bootstrap.Host.Services.GetRequiredService<IApiKeyService>();
                long registrar = await result.Database.AddUserAsync(true, ["read", "write"]);
                long verifier = await result.Database.AddUserAsync(true, ["read"]);
                result.Registrar = await keys.CreateApiKey(new() { UserId = registrar, Permissions = ["write"] }, null);
                result.Verifier = await keys.CreateApiKey(new() { UserId = verifier, Permissions = ["read"] }, null);
                result.Handler = await keys.CreateApiKey(new() { UserId = result.Database.RecipientId, Permissions = ["read", "write"] }, null);
                result.WrongKey = await keys.CreateApiKey(new() { UserId = registrar, Permissions = ["read", "write"] }, null);
            }
            await result.Database.SetSendersAsync(result.Handler.UserId!.Value);
            result.Configuration = new() {
                ["Teams:Approval:Enabled"] = "true",
                ["Teams:Approval:RealmId"] = "processor-fixture", ["Teams:Approval:IssuerBindingId"] = "divoid-fixture",
                ["Teams:Approval:IssuerBindingRevision"] = "v1", ["Teams:Approval:ApproverBindingId"] = "toni-fixture",
                ["Teams:Approval:ApproverBindingRevision"] = "v1", ["Teams:Approval:TenantId"] = TeamsWebhookFixture.TenantId,
                ["Teams:Approval:BotId"] = "28:" + TeamsWebhookFixture.ClientId, ["Teams:Approval:FromId"] = "sender-1",
                ["Teams:Approval:AadObjectId"] = "fixture-aad", ["Teams:Approval:ConversationId"] = "conversation-1",
                ["Teams:Approval:RegistrarUserId"] = result.Registrar.UserId.ToString(), ["Teams:Approval:RegistrarApiKeyId"] = result.Registrar.Id.ToString(),
                ["Teams:Approval:VerifierUserId"] = result.Verifier.UserId.ToString(), ["Teams:Approval:VerifierApiKeyId"] = result.Verifier.Id.ToString(),
                ["Teams:Approval:HandlerUserId"] = result.Handler.UserId.ToString(), ["Teams:Approval:HandlerApiKeyId"] = result.Handler.Id.ToString()
            };
            result.Restart();
            using HttpResponseMessage seed = await result.Routing.Host.Post(result.Routing.Host.Token(), Activity("seed"));
            Assert.That(seed.StatusCode, Is.EqualTo(HttpStatusCode.OK), await seed.Content.ReadAsStringAsync());
            return result;
        } catch {
            result.Dispose();
            throw;
        }
    }

    /// <summary>Recreates only the isolated test host over the same store and pinned configuration.</summary>
    public void Restart() {
        Routing?.Dispose();
        IDBClient client = TeamsApprovalStoreProbe.Wrap(Database.Entities.DBClient);
        StoreProbe = (TeamsApprovalStoreProbe)(object)client;
        Routing = new(Database, Configuration, services => {
            services.AddSingleton<TimeProvider>(Clock);
            services.AddSingleton<IStartupFilter>(Probe);
            services.RemoveAll<IEntityManager>();
            services.AddSingleton<IEntityManager>(new EntityManager(client));
        });
    }

    /// <summary>Creates a complete first-milestone native registration.</summary>
    /// <returns>The immutable request material.</returns>
    public TeamsApprovalRegistration Manifest() {
        string hash = new('a', 64);
        string record = Json.WriteString(new Dictionary<string, object> { ["kind"] = "controlled-effect-check", ["text"] = "Exact <at>x</at> **literal** & ü" });
        string recordHash = TeamsApprovalCodec.TextHash(record);
        string receipt = Json.WriteString(new Dictionary<string, object> { ["operationKey"] = "fixture-operation", ["recordHash"] = recordHash, ["receiptId"] = "receipt-1", ["status"] = "appended" });
        return new() {
            Version = 1, ApprovalId = Guid.NewGuid().ToString("D"), EffectId = Guid.NewGuid().ToString("D"),
            RealmId = "processor-fixture", TaskId = "task-1", RequestHash = hash, PresentationHash = new('b', 64),
            IntentHash = hash, CodeHash = hash, ProfileHash = hash, AdapterRevision = "v1", TargetBindingHash = hash, TestBindingHash = hash,
            RealTarget = new() { Method = "POST", Url = "https://receiver.invalid/append", Purpose = "Append exact record" },
            TestTarget = new() { Method = "POST", Url = "https://isolated.invalid/append", IsolationLabel = "Isolated test receiver" },
            RecordJson = record, RecordHash = recordHash,
            Test = new() { OperationKey = "fixture-operation", HttpStatus = 201, Result = "passed", ReceiptJson = receipt,
                ReceiptHash = TeamsApprovalCodec.TextHash(receipt), CompletedAt = Clock.Now.ToUnixTimeSeconds() },
            ApproverBindingId = "toni-fixture", ApproverBindingRevision = "v1", ExpiresAt = Clock.Now.ToUnixTimeSeconds() + 240
        };
    }

    /// <summary>Sends a private resource request through actual Startup/API-key authentication.</summary>
    /// <param name="method">The HTTP method.</param>
    /// <param name="suffix">The resource suffix.</param>
    /// <param name="key">The purpose key.</param>
    /// <param name="body">The optional raw body.</param>
    /// <returns>The HTTP response.</returns>
    public Task<HttpResponseMessage> Send(HttpMethod method, string suffix, ApiKeyDetails key, string? body = null) =>
        Routing.Host.Send(method, Root + suffix, key.PlaintextKey, body == null ? null : new StringContent(body, Encoding.UTF8, "application/json"));

    /// <summary>Creates an authenticated personal message or native Submit fixture.</summary>
    /// <param name="id">The native activity identifier.</param>
    /// <param name="approval">The optional approval reference.</param>
    /// <param name="answer">The closed native answer.</param>
    /// <returns>The native message payload.</returns>
    public static Dictionary<string, object?> Activity(string id, string? approval = null, string answer = "yes") {
        Dictionary<string, object?> value = TeamsWebhookFixture.Activity();
        value["id"] = id;
        value["conversation"] = new Dictionary<string, object> { ["id"] = "conversation-1", ["conversationType"] = "personal", ["tenantId"] = TeamsWebhookFixture.TenantId };
        value["from"] = new Dictionary<string, object> { ["id"] = "sender-1", ["aadObjectId"] = "fixture-aad" };
        if (approval != null) {
            value.Remove("text");
            value["replyToId"] = "setup-reply";
            value["value"] = new Dictionary<string, object> { ["q"] = approval, ["answer"] = answer };
        }
        return value;
    }

    /// <inheritdoc />
    public void Dispose() {
        Routing?.Dispose();
        Database?.Dispose();
    }
}
