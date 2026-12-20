using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Backend.Extensions;
using Backend.Services.MessageChanges;
using Backend.Services.Transactions;
using Backend.Models.Auth;
using Backend.Models.Users;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.AspNetCore.Services.Errors.Exceptions;
using Pooshit.AspNetCore.Services.Formatters.DataStream;
using Pooshit.AspNetCore.Services.Patches;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Expressions;
using Pooshit.Ocelot.Tokens;

namespace Backend.Services.Auth;

/// <inheritdoc />
public class ApiKeyService : IApiKeyService {
    readonly IEntityManager database;
    readonly IKeyGenerator keyGenerator;
    readonly ILogger<ApiKeyService> logger;
    readonly byte[] pepper;
    readonly UnitOfWorkRunner units;

    /// <summary>
    /// creates a new <see cref="ApiKeyService"/>
    /// </summary>
    /// <param name="database">access to database</param>
    /// <param name="keyGenerator">generator for random keys</param>
    /// <param name="configuration">application configuration (reads DIVOID_KEY_PEPPER)</param>
    /// <param name="logger">logger</param>
    /// <param name="units">The unit-of-work runner.</param>
    public ApiKeyService(IEntityManager database, IKeyGenerator keyGenerator, IConfiguration configuration, ILogger<ApiKeyService> logger, UnitOfWorkRunner units) {
        this.database = database;
        this.keyGenerator = keyGenerator;
        this.logger = logger;
        this.units = units;

        string pepperValue = configuration["DIVOID_KEY_PEPPER"];
        bool authEnabled = configuration.GetValue("Auth:Enabled", true);

        if (string.IsNullOrEmpty(pepperValue) || Encoding.UTF8.GetByteCount(pepperValue) < 32) {
            if (authEnabled)
                throw new MissingPepperException(
                    "DIVOID_KEY_PEPPER is unset or shorter than 32 bytes. The service will not start with Auth:Enabled=true without a valid pepper.");
            logger.LogInformation("DIVOID_KEY_PEPPER is not set; using dev placeholder (Auth:Enabled=false). Set the pepper before enabling auth.");
            pepperValue = "dev-placeholder-pepper-not-for-production-use-0000000";
        }

        pepper = Encoding.UTF8.GetBytes(pepperValue);
    }

    byte[] ComputeHmac(string fullKey) {
        using HMACSHA256 hmac = new(pepper);
        return hmac.ComputeHash(Encoding.UTF8.GetBytes(fullKey));
    }

    static bool ConstantTimeEquals(byte[] a, byte[] b) {
        if (a.Length != b.Length) return false;
        int diff = 0;
        for (int i = 0; i < a.Length; i++)
            diff |= a[i] ^ b[i];
        return diff == 0;
    }

    static readonly string[] ValidPermissions = ["admin", "read", "write"];

    static void ValidatePermissions(string[] permissions) {
        if (permissions == null || permissions.Length == 0)
            throw new ArgumentException("Permissions must be a non-empty array. Allowed values: admin, read, write.");

        foreach (string permission in permissions) {
            bool valid = false;
            foreach (string allowed in ValidPermissions) {
                if (allowed == permission) { valid = true; break; }
            }
            if (!valid)
                throw new ArgumentException($"Unknown permission '{permission}'. Allowed values: admin, read, write.");
        }
    }

    /// <inheritdoc />
    public string GenerateFullKey() => $"{keyGenerator.GenerateKey(2)}.{keyGenerator.GenerateKey(4)}";

    /// <inheritdoc />
    public async Task<ApiKeyDetails> CreateApiKey(ApiKeyParameters apiKey) {
        ValidatePermissions(apiKey.Permissions);
        return await InsertKey(apiKey.UserId, apiKey.Permissions, GenerateFullKey(), null);
    }

    /// <inheritdoc />
    public async Task<ApiKeyDetails> CreateUserWithKey(string name, string email, string[] permissions) {
        ValidatePermissions(permissions);
        using Transaction transaction = database.Transaction();
        ApiKeyDetails key = await InsertUserWithKey(name, email, permissions, GenerateFullKey(), transaction);
        transaction.Commit();
        return key;
    }

    /// <inheritdoc />
    public async Task<EnsureKeyReceipt> EnsureKey(string name, string email, string[] permissions, string fullKey) {
        try {
            ValidatePermissions(permissions);
        } catch (ArgumentException e) {
            throw new ArgumentException($"usage: {e.Message}", e);
        }

        string keyId = fullKey[..fullKey.IndexOf('.')];
        using Transaction transaction = database.Transaction();
        await MessageChangeSchema.LockAsync(database, transaction);

        List<ApiKey> rows = [];
        await foreach (ApiKey row in database.Load<ApiKey>().Where(k => k.KeyId == keyId).ExecuteEntitiesAsync(transaction))
            rows.Add(row);

        if (rows.Count > 1)
            throw new ArgumentException("key_ambiguous: more than one key carries this key id");
        if (rows.Count == 1)
            return await VerifyKey(rows[0], name, permissions, fullKey, transaction);

        if (await database.Load<User>(DB.Count()).Where(u => u.Name == name).ExecuteScalarAsync<long>(transaction) > 0)
            throw new ArgumentException("name_taken: the key id is unknown but a user with this name already exists");

        ApiKeyDetails key = await InsertUserWithKey(name, email, permissions, fullKey, transaction);
        transaction.Commit();
        return new() {
            Outcome = "created",
            UserId = key.UserId.Value,
            ApiKeyId = key.Id,
            KeyId = key.KeyId,
            Permissions = key.Permissions
        };
    }

    async Task<EnsureKeyReceipt> VerifyKey(ApiKey row, string name, string[] permissions, string fullKey, Transaction transaction) {
        if (!ConstantTimeEquals(ComputeHmac(fullKey), row.KeyHash))
            throw new ArgumentException("key_mismatch: the key id exists but the key does not match it");

        User user = await database.Load<User>().Where(u => u.Id == row.UserId).ExecuteEntityAsync(transaction);
        if (!row.Enabled || row.ExpiresAt < DateTime.UtcNow || user == null || !user.Enabled)
            throw new ArgumentException("key_unusable: the key or its user is disabled, expired or missing");

        string[] granted = BuildDetails(row).Permissions;
        if (user.Name != name || !granted.ToHashSet().SetEquals(permissions))
            throw new ArgumentException("principal_mismatch: the key belongs to a different name or permission set");

        return new() {
            Outcome = "verified",
            UserId = user.Id,
            ApiKeyId = row.Id,
            KeyId = row.KeyId,
            Permissions = granted
        };
    }

    async Task<ApiKeyDetails> InsertUserWithKey(string name, string email, string[] permissions, string fullKey, Transaction transaction) {
        long userId = await database.Insert<User>()
                                    .Columns(u => u.Name, u => u.Email, u => u.Enabled, u => u.CreatedAt)
                                    .Values(name, email, true, DateTime.UtcNow)
                                    .ReturnID()
                                    .ExecuteAsync(transaction);
        return await InsertKey(userId, permissions, fullKey, transaction);
    }

    async Task<ApiKeyDetails> InsertKey(long? userId, string[] permissions, string fullKey, Transaction transaction) {
        string keyId = fullKey[..fullKey.IndexOf('.')];
        DateTime now = DateTime.UtcNow;

        long id = await database.Insert<ApiKey>()
                                .Columns(k => k.UserId, k => k.KeyId, k => k.KeyHash, k => k.Permissions, k => k.Enabled, k => k.CreatedAt)
                                .Values(userId ?? 0, keyId, ComputeHmac(fullKey), Json.WriteString(permissions), true, now)
                                .ReturnID()
                                .ExecuteAsync(transaction);

        logger.LogInformation("event=apikey.created keyId={KeyId} userId={UserId} permissions={Permissions}",
            keyId, userId, string.Join(",", permissions));

        return new() {
            Id = id,
            KeyId = keyId,
            Permissions = permissions,
            Enabled = true,
            CreatedAt = now,
            UserId = userId,
            PlaintextKey = fullKey
        };
    }

    /// <inheritdoc />
    public async Task<ApiKeyDetails> GetApiKey(string fullKey) {
        if (string.IsNullOrEmpty(fullKey))
            throw new NotFoundException<ApiKey>("(empty)");

        int dotIndex = fullKey.IndexOf('.');
        if (dotIndex < 0)
            throw new NotFoundException<ApiKey>(fullKey);

        string keyId = fullKey.Substring(0, dotIndex);

        ApiKey row = await database.Load<ApiKey>()
                                   .Where(k => k.KeyId == keyId)
                                   .ExecuteEntityAsync();
        if (row == null)
            throw new NotFoundException<ApiKey>(keyId);

        byte[] expected = ComputeHmac(fullKey);
        if (!ConstantTimeEquals(expected, row.KeyHash))
            throw new NotFoundException<ApiKey>(keyId);

        if (!row.Enabled)
            throw new InvalidOperationException("disabled_key");
        if (row.ExpiresAt.HasValue && row.ExpiresAt.Value < DateTime.UtcNow)
            throw new InvalidOperationException("expired");

        // Check parent user
        User user = await database.Load<User>()
                                  .Where(u => u.Id == row.UserId)
                                  .ExecuteEntityAsync();
        if (user == null || !user.Enabled)
            throw new InvalidOperationException("disabled_user");

        long rowId = row.Id;
        try {
            DateTime usedAt = DateTime.UtcNow;
            await database.Update<ApiKey>()
                          .Set(k => k.LastUsedAt == usedAt)
                          .Where(k => k.Id == rowId)
                          .ExecuteAsync();
        } catch (Exception e) {
            logger.LogWarning(e, "event=apikey.lastused.failed keyId={KeyId}", keyId);
        }

        return BuildDetails(row);
    }

    /// <inheritdoc />
    public async Task<ApiKeyDetails> GetApiKeyById(long keyId) {
        ApiKeyMapper mapper = new();
        ApiKeyDetails key = await mapper.EntityFromOperation(mapper.CreateOperation(database).Where(k => k.Id == keyId));
        if (key == null)
            throw new NotFoundException<ApiKey>(keyId);
        return key;
    }

    /// <inheritdoc />
    public AsyncPageResponseWriter<ApiKeyDetails> ListApiKeys(ListFilter filter = null) {
        filter ??= new();
        ApiKeyMapper mapper = new();
        return new(
            mapper.EntitiesFromOperation(mapper.CreateOperation(database, filter.Fields)),
            () => mapper.CreateOperation(database, DB.Count()).ExecuteScalarAsync<long>(),
            filter.Continue
        );
    }

    /// <inheritdoc />
    public async Task<ApiKeyDetails> UpdateApiKey(long keyId, params PatchOperation[] patches) {
        await units.RunAsync(async work => {
            ApiKey before = await database.Load<ApiKey>(key => key.UserId, key => key.Enabled, key => key.Permissions, key => key.ExpiresAt)
                .Where(key => key.Id == keyId).ExecuteEntityAsync(work.Transaction);
            if (await database.Update<ApiKey>().Patch(patches).Where(key => key.Id == keyId).ExecuteAsync(work.Transaction) == 0)
                throw new NotFoundException<ApiKey>(keyId);
            ApiKey after = await database.Load<ApiKey>(key => key.UserId, key => key.Enabled, key => key.Permissions, key => key.ExpiresAt)
                .Where(key => key.Id == keyId).ExecuteEntityAsync(work.Transaction);
            if (before.UserId != after.UserId || before.Enabled != after.Enabled || before.Permissions != after.Permissions || before.ExpiresAt != after.ExpiresAt)
                work.RecordAuthority(keyId: keyId);
        }, serializable: false);
        return await GetApiKeyById(keyId);
    }

    /// <inheritdoc />
    public async Task DeleteApiKey(long keyId) {
        ApiKeyDetails key = await GetApiKeyById(keyId);
        await units.RunAsync(async work => {
            if (await database.Delete<ApiKey>().Where(key => key.Id == keyId).ExecuteAsync(work.Transaction) == 0)
                throw new NotFoundException<ApiKey>(keyId);
            work.RecordAuthority(keyId: keyId);
        }, serializable: false);
        logger.LogInformation("event=apikey.deleted keyId={KeyId}", key.KeyId);
    }

    /// <inheritdoc />
    public async Task<bool> AnyAdminKeyExists() {
        IAsyncEnumerable<ApiKey> keys = database.Load<ApiKey>()
                                                .Where(k => k.Enabled == true)
                                                .ExecuteEntitiesAsync();
        await foreach (ApiKey key in keys) {
            if (string.IsNullOrEmpty(key.Permissions)) continue;
            string[] perms = Json.Read<string[]>(key.Permissions);
            foreach (string p in perms) {
                if (p == "admin") return true;
            }
        }
        return false;
    }

    static ApiKeyDetails BuildDetails(ApiKey row) {
        return new() {
            Id = row.Id,
            KeyId = row.KeyId,
            UserId = row.UserId,
            Permissions = string.IsNullOrEmpty(row.Permissions) ? [] : Json.Read<string[]>(row.Permissions),
            Enabled = row.Enabled,
            CreatedAt = row.CreatedAt,
            LastUsedAt = row.LastUsedAt,
            ExpiresAt = row.ExpiresAt
        };
    }
}
