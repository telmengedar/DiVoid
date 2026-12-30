using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Backend.Extensions;
using Backend.Init;
using Backend.Services.Organizations;
using Backend.Services.Transactions;
using Backend.Models.Auth;
using Backend.Models.Nodes;
using Backend.Models.Users;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.AspNetCore.Services.Errors.Exceptions;
using Pooshit.AspNetCore.Services.Formatters.DataStream;
using Pooshit.AspNetCore.Services.Patches;
using Pooshit.Json;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Expressions;
using Pooshit.Ocelot.Tokens;

namespace Backend.Services.Users;

/// <inheritdoc />
public class UserService : IUserService {
    readonly IEntityManager database;
    readonly UnitOfWorkRunner units;

    /// <summary>
    /// creates a new <see cref="UserService"/>
    /// </summary>
    /// <param name="database">access to database</param>
    /// <param name="units">The unit-of-work runner.</param>
    public UserService(IEntityManager database, UnitOfWorkRunner units) {
        this.database = database;
        this.units = units;
    }

    /// <inheritdoc />
    public async Task<UserDetails> CreateUser(UserParameters parameters) {
        DateTime now = DateTime.UtcNow;
        using Transaction transaction = database.Transaction();
        await OrganizationService.ValidateReference(database, parameters.OrganizationId, transaction);
        long id = await database.Insert<User>()
                                .Columns(u => u.Name, u => u.Email, u => u.Enabled, u => u.CreatedAt, u => u.OrganizationId)
                                .Values(parameters.Name, parameters.Email, true, now, parameters.OrganizationId)
                                .ReturnID()
                                .ExecuteAsync(transaction);
        transaction.Commit();
        return await GetUserById(id);
    }

    /// <inheritdoc />
    public async Task<bool> IsEnabled(long userId, Transaction transaction = null) =>
        await database.Load<User>(DB.Count()).Where(u => u.Id == userId && u.Enabled).ExecuteScalarAsync<long>(transaction) == 1;

    /// <inheritdoc />
    public async Task<bool> HoldsAdminPermission(long userId, Transaction transaction = null) {
        User user = await database.Load<User>(u => u.Permissions).Where(u => u.Id == userId).ExecuteEntityAsync(transaction);
        if (GrantsAdmin(user?.Permissions))
            return true;
        DateTime now = DateTime.UtcNow;
        await foreach (ApiKey key in database.Load<ApiKey>(k => k.Permissions).Where(k => k.UserId == userId && k.Enabled && (k.ExpiresAt == null || k.ExpiresAt > now)).ExecuteEntitiesAsync(transaction))
            if (GrantsAdmin(key.Permissions))
                return true;
        return false;
    }

    internal static bool GrantsAdmin(string permissions) =>
        !string.IsNullOrEmpty(permissions) && (Json.Read<string[]>(permissions) ?? []).Contains("admin");

    /// <inheritdoc />
    public async Task<UserDetails> GetUserById(long userId) {
        UserMapper mapper = new();
        UserDetails user = await mapper.EntityFromOperation(mapper.CreateOperation(database).Where(u => u.Id == userId));
        if (user == null)
            throw new NotFoundException<User>(userId);
        return user;
    }

    /// <inheritdoc />
    public AsyncPageResponseWriter<UserDetails> ListUsers(ListFilter filter = null) {
        filter ??= new();
        UserMapper mapper = new();
        return new(
            mapper.EntitiesFromOperation(mapper.CreateOperation(database, filter.Fields), filter.Fields),
            () => mapper.CreateOperation(database, DB.Count()).ExecuteScalarAsync<long>(),
            filter.Continue
        );
    }

    /// <inheritdoc />
    public Task<UserDetails> UpdateUser(long userId, params PatchOperation[] patches) => Update(userId, patches, ownedHomeNodeOnly: false);

    /// <inheritdoc />
    public Task<UserDetails> UpdateOwnProfile(long userId, params PatchOperation[] patches) => Update(userId, patches, ownedHomeNodeOnly: true);

    async Task<UserDetails> Update(long userId, PatchOperation[] patches, bool ownedHomeNodeOnly) {
        await units.RunAsync(async work => {
            await ValidateHomeNodeClaim(userId, patches, ownedHomeNodeOnly, work.Transaction);
            await OrganizationService.ValidatePatchReference(database, patches, "/organizationId", work.Transaction);
            if (await database.Update<User>().Patch(patches).Where(user => user.Id == userId).ExecuteAsync(work.Transaction) == 0)
                throw new NotFoundException<User>(userId);
            work.RecordAuthority(userId: userId);
        }, serializable: false);
        return await GetUserById(userId);
    }

    async Task ValidateHomeNodeClaim(long userId, PatchOperation[] patches, bool ownedOnly, Transaction transaction) {
        foreach (PatchOperation patch in patches.Where(p => string.Equals(p.Path, "/homeNodeId", StringComparison.OrdinalIgnoreCase))) {
            if (patch.Op != Patch.Op_Replace)
                throw new ArgumentException("The home node supports replace only.");
            long? nodeId = (long?)DatabasePatchExtensions.ConvertValue(patch, typeof(long?));
            if (nodeId == null)
                continue;
            await SchemaLock.AcquireAsync(database, transaction);
            if (ownedOnly && await database.Load<Node>(DB.Count()).Where(n => n.Id == nodeId && n.OwnerId == userId).ExecuteScalarAsync<long>(transaction) == 0)
                throw new ArgumentException("The home node has to be an existing node of your own.");
            if (await database.Load<User>(DB.Count()).Where(u => u.HomeNodeId == nodeId && u.Id != userId).ExecuteScalarAsync<long>(transaction) > 0)
                throw new ArgumentException("The node is already the home node of another user.");
        }
    }

    /// <inheritdoc />
    public async Task DeleteUser(long userId) {
        await units.RunAsync(async work => {
            if (await database.Delete<User>().Where(user => user.Id == userId).ExecuteAsync(work.Transaction) == 0)
                throw new NotFoundException<User>(userId);
            work.RecordAuthority(userId: userId);
        }, serializable: false);
    }

    /// <inheritdoc />
    public async Task<bool> AnyAdminHasEmail() {
        // Iterate all keys to find admin ones, then check if their users have emails.
        // Admin key count is trivially small in practice.
        IAsyncEnumerable<ApiKey> keys = database.Load<ApiKey>().ExecuteEntitiesAsync();
        await foreach (ApiKey key in keys) {
            if (string.IsNullOrEmpty(key.Permissions)) continue;
            string[] perms = Json.Read<string[]>(key.Permissions);
            bool isAdmin = false;
            foreach (string p in perms) {
                if (p == "admin") { isAdmin = true; break; }
            }
            if (!isAdmin) continue;

            User user = await database.Load<User>()
                                      .Where(u => u.Id == key.UserId)
                                      .ExecuteEntityAsync();
            if (user != null && !string.IsNullOrEmpty(user.Email))
                return true;
        }
        return false;
    }
}
