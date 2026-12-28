using System.Net;
using Backend.Errors.Exceptions;
using Backend.Models.Auth;
using Backend.Models.Nodes;
using Backend.Models.Users;
using Backend.Services.Auth;
using Backend.Services.MessageChanges;
using Backend.Services.NodeChanges;
using Backend.Services.Nodes;
using Microsoft.Data.Sqlite;
using Pooshit.AspNetCore.Services.Errors.Exceptions;
using Pooshit.Json;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Info;

namespace Backend.Services.ChangeStreams;

/// <summary>Hands committed changes to the node and inbox streams of this process.</summary>
public sealed class ChangeHub : IHostedService {
    readonly object gate = new();
    readonly HashSet<ChangeSubscription> subscriptions = [];
    long generation;
    bool listening;
    bool stopping;

    internal async Task<NodeChangeSubscription> SubscribeNodesAsync(IEntityManager database, long keyId, string presentedKeyId, long userId, NodeChangeFilter request, CancellationToken cancellationToken) {
        NodeChangeFilter filter = request.Validate();
        for (int attempt = 0; attempt < 4; ++attempt) {
            cancellationToken.ThrowIfCancellationRequested();
            long observed;
            lock (gate)
                observed = generation;
            NodeChangeAuthority authority;
            try {
                authority = await ReadAuthorityAsync(database, keyId, presentedKeyId, userId, filter);
            } catch (SqliteException exception) when (exception.SqliteErrorCode is 5 or 6) {
                throw Busy();
            }
            lock (gate) {
                if (observed != generation)
                    continue;
                if (Unavailable(database))
                    throw new ChangeStreamException(HttpStatusCode.ServiceUnavailable, "graph_change_unavailable", "The change stream is unavailable.");
                if (authority.ExpiresAt.HasValue && authority.ExpiresAt.Value <= DateTime.UtcNow)
                    throw new AuthenticationFailedException("The API key is no longer eligible.");
                if (authority.Failure != null)
                    throw authority.Failure;
                if (Full<NodeChangeSubscription>(keyId, 128, 8))
                    throw new ChangeStreamException(HttpStatusCode.TooManyRequests, "graph_change_capacity", "The change-stream connection limit is reached.");
                NodeChangeSubscription subscription = new(this, Coverage(database), keyId, userId, authority.Admin, authority.OrganizationId, filter);
                subscription.ArmExpiry(authority.ExpiresAt);
                subscriptions.Add(subscription);
                return subscription;
            }
        }
        throw Busy();
    }

    internal async Task<MessageChangeSubscription> SubscribeInboxAsync(IEntityManager database, IApiKeyService keys, HttpContext context, long keyId, long userId, CancellationToken cancellationToken) {
        MessageChangeSubscription subscription;
        lock (gate) {
            if (Unavailable(database))
                throw new ChangeStreamException(HttpStatusCode.ServiceUnavailable, "inbox_changes_unavailable", "The inbox change stream is unavailable.");
            if (Full<MessageChangeSubscription>(keyId, 8, 2))
                throw new ChangeStreamException(HttpStatusCode.TooManyRequests, "inbox_changes_capacity", "The inbox change-stream connection limit is reached.");
            subscription = new MessageChangeSubscription(this, Coverage(database), keys, context, keyId, userId);
            subscriptions.Add(subscription);
        }
        try {
            await subscription.AuthorizeAsync(cancellationToken);
            return subscription;
        } catch {
            await subscription.DisposeAsync();
            throw;
        }
    }

    static ChangeStreamException Busy() => new(HttpStatusCode.ServiceUnavailable, "graph_change_registration_busy", "A stable registration could not be established. Reconnect and resynchronize.");

    static string Coverage(IEntityManager database) => database.DBClient.DBInfo is PostgreInfo ? "postgres-database" : "this-process";

    bool Unavailable(IEntityManager database) => stopping || !listening && database.DBClient.DBInfo is PostgreInfo;

    bool Full<T>(long keyId, int total, int perKey) where T : ChangeSubscription {
        T[] existing = subscriptions.OfType<T>().ToArray();
        return existing.Length >= total || existing.Count(subscription => subscription.KeyId == keyId) >= perKey;
    }

    static async Task<NodeChangeAuthority> ReadAuthorityAsync(IEntityManager database, long keyId, string presentedKeyId, long userId, NodeChangeFilter filter) {
        ApiKey key = await database.Load<ApiKey>(row => row.Id, row => row.KeyId, row => row.UserId, row => row.Enabled, row => row.Permissions, row => row.ExpiresAt)
            .Where(row => row.Id == keyId).ExecuteEntityAsync();
        User user = await database.Load<User>(row => row.Id, row => row.Enabled, row => row.OrganizationId).Where(row => row.Id == userId).ExecuteEntityAsync();
        if (key == null || key.KeyId != presentedKeyId || key.UserId != userId || !key.Enabled || user == null || !user.Enabled || key.ExpiresAt <= DateTime.UtcNow)
            return new NodeChangeAuthority(false, key?.ExpiresAt, new AuthenticationFailedException("The API key is no longer eligible."));
        string[] permissions = string.IsNullOrEmpty(key.Permissions) ? [] : Json.Read<string[]>(key.Permissions) ?? [];
        bool admin = permissions.Contains("admin", StringComparer.Ordinal);
        if (!admin && !permissions.Contains("read", StringComparer.Ordinal) && !permissions.Contains("write", StringComparer.Ordinal))
            return new NodeChangeAuthority(false, key.ExpiresAt, new AuthorizationFailedException("The API key requires read permission."));
        foreach (long id in filter.Id.Append(filter.RootNodeId).Distinct()) {
            Node node = await database.Load<Node>(row => row.Id, row => row.RootNodeId, row => row.OwnerId, row => row.Access, row => row.OrganizationId)
                .Where(row => row.Id == id).ExecuteEntityAsync();
            if (node == null || !NodeAuthorization.IsAllowed(node.OwnerId, node.Access, node.OrganizationId, userId, admin, user.OrganizationId) ||
                id != filter.RootNodeId && node.RootNodeId != filter.RootNodeId)
                return new NodeChangeAuthority(admin, key.ExpiresAt, new NotFoundException<Node>("Requested scope is unavailable."));
        }
        return new NodeChangeAuthority(admin, key.ExpiresAt, null, user.OrganizationId);
    }

    internal void Publish(IReadOnlyList<ChangeRecord> changes) {
        ChangeSubscription[] closed;
        lock (gate) {
            ++generation;
            foreach (ChangeSubscription subscription in subscriptions)
                foreach (ChangeRecord change in changes)
                    subscription.Apply(change);
            closed = subscriptions.Where(subscription => subscription.Closed).ToArray();
            subscriptions.ExceptWith(closed);
        }
        foreach (ChangeSubscription subscription in closed)
            subscription.Cancel();
    }

    internal bool Admit(ChangeSubscription subscription) {
        bool admitted;
        lock (gate)
            admitted = !stopping && !subscription.Closed && !subscription.Expired;
        if (!admitted)
            Remove(subscription);
        return admitted;
    }

    internal void Remove(ChangeSubscription subscription) {
        lock (gate) {
            if (!subscriptions.Remove(subscription))
                return;
            subscription.Close();
        }
        subscription.Cancel();
    }

    internal void Resume() {
        lock (gate)
            listening = true;
    }

    internal void Suspend() {
        lock (gate)
            listening = false;
        Reset();
    }

    internal void Reset() {
        ChangeSubscription[] closed;
        lock (gate) {
            ++generation;
            closed = subscriptions.ToArray();
            foreach (ChangeSubscription subscription in closed)
                subscription.Close();
            subscriptions.Clear();
        }
        foreach (ChangeSubscription subscription in closed)
            subscription.Cancel();
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) {
        lock (gate)
            stopping = true;
        Reset();
        return Task.CompletedTask;
    }
}
