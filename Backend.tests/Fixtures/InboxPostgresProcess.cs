using Backend.Models.Auth;
using Backend.Models.Messages;
using Backend.Models.Users;
using Backend.Services.Auth;
using Backend.Services.ChangeStreams;
using Backend.Services.MessageChanges;
using Backend.Services.Messages;
using Backend.Services.Transactions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Pooshit.Ocelot.Entities;

namespace Backend.tests.Fixtures;

internal sealed class InboxPostgresProcess : IAsyncDisposable {
    readonly IEntityManager database;
    readonly ChangeHub hub = new();
    readonly ChangeListener listener;
    readonly ApiKeyService keys;
    readonly MessageService messages;
    ApiKeyDetails key = null!;

    InboxPostgresProcess(IEntityManager database) {
        this.database = database;
        listener = new ChangeListener(database, hub, NullLogger<ChangeListener>.Instance);
        UnitOfWorkRunner units = new(database, hub, []);
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection([new("DIVOID_KEY_PEPPER", JwtAuthFixture.TestPepper)]).Build();
        keys = new ApiKeyService(database, new KeyGenerator(), configuration, NullLogger<ApiKeyService>.Instance, units);
        messages = new MessageService(database, units);
    }

    internal long UserId { get; private set; }

    internal static async Task<InboxPostgresProcess> StartAsync(IEntityManager database) {
        InboxPostgresProcess process = new(database);
        process.UserId = await database.Insert<User>().Columns(user => user.Name, user => user.Enabled, user => user.Permissions, user => user.CreatedAt)
            .Values("inbox-user", true, "[]", DateTime.UtcNow).ReturnID().ExecuteAsync();
        process.key = await process.keys.CreateApiKey(new ApiKeyParameters { UserId = process.UserId, Permissions = ["read"] });
        await process.listener.StartAsync(default);
        return process;
    }

    internal Task<MessageChangeSubscription> SubscribeAsync() {
        DefaultHttpContext context = new();
        context.Request.Headers.Authorization = "Bearer " + key.PlaintextKey;
        return hub.SubscribeInboxAsync(database, keys, context, key.Id, UserId, default);
    }

    internal Task<long> SendAsync() => messages.Insert(UserId, new MessageDetails { RecipientId = UserId, Subject = "schema", Body = "private" });

    /// <inheritdoc />
    public async ValueTask DisposeAsync() => await listener.StopAsync(default);
}
