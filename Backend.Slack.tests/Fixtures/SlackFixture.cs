using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Backend.Models.Messages;
using Backend.Models.Nodes;
using Backend.Models.Slack;
using Backend.Services.Messages;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Entities;

namespace Backend.tests.Fixtures;

/// <summary>A Slack-enabled host over an isolated database with a stand-in for Slack.</summary>
public sealed class SlackFixture : IDisposable {
    /// <summary>The synthetic signing secret.</summary>
    public const string Secret = "synthetic-signing-secret";

    /// <summary>The synthetic bot token.</summary>
    public const string BotToken = "xoxb-synthetic-token";

    /// <summary>The server pepper of the API keys.</summary>
    public const string Pepper = "slack-test-pepper-0000000000000000000000000";

    /// <summary>The Slack app.</summary>
    public const string App = "A0APP";

    /// <summary>The own workspace.</summary>
    public const string OwnTeam = "T0OWN";

    /// <summary>A partner workspace.</summary>
    public const string PartnerTeam = "T0PARTNER";

    /// <summary>The bot's own user.</summary>
    public const string BotUser = "U0BOT";

    /// <summary>A member of the own workspace.</summary>
    public const string Member = "U0MEMBER";

    /// <summary>A member of the partner workspace.</summary>
    public const string Partner = "U0PARTNER";

    /// <summary>A channel the bot is a member of.</summary>
    public const string Channel = "C0OPEN";

    readonly WebApplicationFactory<Backend.Host.Program> factory;
    readonly IHttpService http;
    int sequence;

    SlackFixture(SlackDatabase database, long recipientId, long administratorId, Dictionary<string, string?> overrides,
        Action<IServiceCollection>? configureServices) {
        Database = database;
        RecipientId = recipientId;
        AdministratorId = administratorId;
        Dictionary<string, string?> configuration = new() {
            ["Slack:Enabled"] = "true",
            ["Slack:SigningSecret"] = Secret,
            ["Slack:BotToken"] = BotToken,
            ["Auth:Enabled"] = "true",
            ["Keycloak:Audience"] = "divoid-tests",
            ["DIVOID_KEY_PEPPER"] = Pepper
        };
        foreach (KeyValuePair<string, string?> item in overrides)
            if (item.Value == null)
                configuration.Remove(item.Key);
            else
                configuration[item.Key] = item.Value;
        factory = TestSetup.CreateTestFactory<Backend.Host.Program>(databasePath: ":memory:", configuration: configuration,
            configureServices: services => {
                services.RemoveAll<IHostedService>();
                services.RemoveAll<IEntityManager>();
                services.AddSingleton(database.Entities);
                services.RemoveAll<IMessageService>();
                services.AddTransient<IMessageService>(provider => provider.GetRequiredService<MessageService>());
                services.AddSingleton<ILoggerProvider>(Logs);
                services.ConfigureAll<HttpClientFactoryOptions>(options =>
                    options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = Slack));
                configureServices?.Invoke(services);
            });
        http = new HttpService(factory.Server.CreateHandler());
    }

    /// <summary>The isolated persistence.</summary>
    public SlackDatabase Database { get; }

    /// <summary>The stand-in for Slack.</summary>
    public SlackApiHandler Slack { get; } = new();

    /// <summary>The captured log.</summary>
    public LogCapture Logs { get; } = new();

    /// <summary>The application services.</summary>
    public IServiceProvider Services => factory.Services;

    /// <summary>The bound recipient.</summary>
    public long RecipientId { get; }

    /// <summary>An enabled administrator besides the recipient.</summary>
    public long AdministratorId { get; }

    /// <summary>Creates a bound recipient who may send freely, a member, a partner and an open-capable channel without any partner channel.</summary>
    /// <param name="postgres">Whether to run on PostgreSQL.</param>
    /// <param name="overrides">Configuration which replaces the defaults.</param>
    /// <param name="bind">Whether the app is bound to the recipient.</param>
    /// <param name="recipientPermissions">The account permissions of the recipient.</param>
    /// <param name="configureServices">Further replacements of application services.</param>
    /// <param name="allowSender">Whether the sender setting names the recipient.</param>
    /// <returns>The running fixture.</returns>
    public static async Task<SlackFixture> CreateAsync(bool postgres = false, Dictionary<string, string?>? overrides = null,
        bool bind = true, string[]? recipientPermissions = null, Action<IServiceCollection>? configureServices = null,
        bool allowSender = true) {
        SlackDatabase database = await SlackDatabase.CreateAsync(postgres);
        long recipient = await database.AddUserAsync(recipientPermissions ?? ["read", "write"]);
        long administrator = await database.AddUserAsync("read", "write", "admin");
        if (bind)
            await database.AddBindingAsync(App, recipient, recipient, Secret);
        SlackFixture fixture = new(database, recipient, administrator, overrides ?? new Dictionary<string, string?>(), configureServices);
        fixture.Slack.Users[Member] = User(OwnTeam, "Ada Member");
        fixture.Slack.Users[Partner] = User(PartnerTeam, "Pat Partner");
        fixture.Slack.Channels[Channel] = new Dictionary<string, object> { ["is_member"] = true };
        if (allowSender)
            await fixture.SetSendersAsync(recipient);
        return fixture;
    }

    /// <summary>Builds the lookup answer of a human user.</summary>
    /// <param name="team">The workspace of the user.</param>
    /// <param name="displayName">The shown name.</param>
    /// <returns>The user fields.</returns>
    public static Dictionary<string, object> User(string team, string displayName) => new() {
        ["team_id"] = team, ["name"] = "account", ["is_bot"] = false,
        ["profile"] = new Dictionary<string, object> { ["display_name"] = displayName }
    };

    /// <summary>The name of the setting of the open channels.</summary>
    public const string PartnerSetting = "slack.partner-channels";

    /// <summary>The name of the setting of the allowed senders.</summary>
    public const string SenderSetting = "slack.allowed-senders";

    /// <summary>Stores the channels which are open for partners.</summary>
    /// <param name="channels">The open channels, none when empty.</param>
    /// <returns>The asynchronous write.</returns>
    public Task SetPartnersAsync(params string[] channels) => Database.SetSettingAsync(PartnerSetting, Json.WriteString(channels));

    /// <summary>Stores the users who may send freely.</summary>
    /// <param name="userIds">The allowed users, nobody when empty.</param>
    /// <returns>The asynchronous write.</returns>
    public Task SetSendersAsync(params long[] userIds) => Database.SetSettingAsync(SenderSetting, Json.WriteString(userIds));

    /// <summary>Builds the event of a human message with a fresh timestamp.</summary>
    /// <param name="user">The writing user.</param>
    /// <param name="channel">The conversation.</param>
    /// <param name="type">The event type.</param>
    /// <returns>The event fields.</returns>
    public Dictionary<string, object> Message(string user = Member, string channel = Channel, string type = "message") => new() {
        ["type"] = type, ["user"] = user, ["channel"] = channel, ["text"] = "hello agent",
        ["ts"] = "1700000000." + Interlocked.Increment(ref sequence).ToString("D6")
    };

    /// <summary>Wraps an event into the body Slack posts.</summary>
    /// <param name="received">The event fields.</param>
    /// <param name="shared">The shared mark, absent when <c>null</c>.</param>
    /// <returns>The request fields.</returns>
    public static Dictionary<string, object> Envelope(Dictionary<string, object> received, bool? shared = false) {
        Dictionary<string, object> envelope = new() {
            ["type"] = "event_callback", ["api_app_id"] = App, ["team_id"] = OwnTeam, ["event"] = received
        };
        if (shared != null)
            envelope["is_ext_shared_channel"] = shared.Value;
        return envelope;
    }

    /// <summary>Posts an event the way Slack signs it.</summary>
    /// <param name="received">The event fields.</param>
    /// <param name="shared">The shared mark, absent when <c>null</c>.</param>
    /// <returns>The response.</returns>
    public Task<HttpResponseMessage> PostEventAsync(Dictionary<string, object> received, bool? shared = false) =>
        PostAsync(Json.WriteString(Envelope(received, shared)));

    /// <summary>Posts a raw body with a signature.</summary>
    /// <param name="body">The request body.</param>
    /// <param name="timestamp">The signed time, now when absent.</param>
    /// <param name="secret">The signing secret.</param>
    /// <param name="signedBody">The body the signature covers when it differs from the sent one.</param>
    /// <param name="interaction">Whether the body goes to the interactions route instead of the events route.</param>
    /// <returns>The response.</returns>
    public async Task<HttpResponseMessage> PostAsync(string body, long? timestamp = null, string secret = Secret, string? signedBody = null,
        bool interaction = false) {
        string sent = (timestamp ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds()).ToString();
        string signature = "v0=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret),
            Encoding.UTF8.GetBytes($"v0:{sent}:{signedBody ?? body}")));
        using HttpRequestMessage request = new(HttpMethod.Post,
            Rest.Path(TestSetup.BaseUrl, interaction ? "api/slack/interactions" : "api/slack/events"));
        request.Content = new StringContent(body, Encoding.UTF8, interaction ? "application/x-www-form-urlencoded" : "application/json");
        request.Headers.Add("X-Slack-Request-Timestamp", sent);
        request.Headers.Add("X-Slack-Signature", signature);
        return await http.Send<HttpResponseMessage>(request, null);
    }

    /// <summary>Builds the form body Slack posts for a click.</summary>
    /// <param name="click">The interaction fields.</param>
    /// <returns>The form encoded body.</returns>
    public static string Form(Dictionary<string, object> click) => "payload=" + WebUtility.UrlEncode(Json.WriteString(click));

    /// <summary>Posts a click the way Slack signs it.</summary>
    /// <param name="click">The interaction fields.</param>
    /// <returns>The response.</returns>
    public Task<HttpResponseMessage> PostClickAsync(Dictionary<string, object> click) => PostAsync(Form(click), interaction: true);

    /// <summary>Reads an address of the API with a bearer credential.</summary>
    /// <param name="address">The absolute address.</param>
    /// <param name="key">The API key, anonymous when absent.</param>
    /// <returns>The response.</returns>
    public async Task<HttpResponseMessage> GetAsync(string address, string? key = null) {
        using HttpRequestMessage request = new(HttpMethod.Get, address);
        if (key != null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return await http.Send<HttpResponseMessage>(request, null);
    }

    /// <summary>Sends a request with a bearer credential.</summary>
    /// <param name="method">The request method.</param>
    /// <param name="address">The absolute address.</param>
    /// <param name="key">The API key.</param>
    /// <param name="content">The request content.</param>
    /// <returns>The response.</returns>
    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string address, string key, HttpContent? content = null) {
        using HttpRequestMessage request = new(method, address);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Content = content;
        return await http.Send<HttpResponseMessage>(request, null);
    }

    /// <summary>Delivers one event and names the inbox message it became.</summary>
    /// <param name="received">The event fields.</param>
    /// <returns>The inbox message identifier.</returns>
    public async Task<long> DeliverAsync(Dictionary<string, object> received) {
        await PostEventAsync(received);
        return (await RecordsAsync())[^1].MessageId;
    }

    /// <summary>The send records.</summary>
    /// <returns>The records of all sends.</returns>
    public async Task<List<SlackDelivery>> DeliveriesAsync() {
        List<SlackDelivery> deliveries = new();
        await foreach (SlackDelivery delivery in Database.Entities.Load<SlackDelivery>().ExecuteEntitiesAsync())
            deliveries.Add(delivery);
        return deliveries;
    }

    /// <summary>The inbox messages of the recipient.</summary>
    /// <returns>The messages in insertion order.</returns>
    public async Task<List<Message>> MessagesAsync() {
        List<Message> messages = new();
        await foreach (Message message in Database.Entities.Load<Message>().OrderBy(message => message.Id).ExecuteEntitiesAsync())
            messages.Add(message);
        return messages;
    }

    /// <summary>The Slack records.</summary>
    /// <returns>The records in insertion order.</returns>
    public async Task<List<SlackInbound>> RecordsAsync() {
        List<SlackInbound> records = new();
        await foreach (SlackInbound record in Database.Entities.Load<SlackInbound>().OrderBy(row => row.MessageId).ExecuteEntitiesAsync())
            records.Add(record);
        return records;
    }

    /// <inheritdoc />
    public void Dispose() {
        factory.Dispose();
        Slack.Dispose();
        Database.Dispose();
    }
}
