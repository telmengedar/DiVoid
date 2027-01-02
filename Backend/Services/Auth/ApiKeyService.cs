using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Backend.Errors.Exceptions;
using Backend.Extensions;
using Backend.Init;
using Backend.Services.Transactions;
using Backend.Services.Users;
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
    static readonly TimeSpan EnrollmentLifetime = TimeSpan.FromHours(24);
    static readonly TimeSpan ReleaseLifetime = TimeSpan.FromMinutes(15);
    static readonly string[] ExchangeablePermissions = ["read", "write", "enroll"];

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

    byte[] ComputeHmac(string text) {
        using HMACSHA256 hmac = new(pepper);
        return hmac.ComputeHash(Encoding.UTF8.GetBytes(text));
    }

    static bool ConstantTimeEquals(byte[] a, byte[] b) {
        if (a.Length != b.Length) return false;
        int diff = 0;
        for (int i = 0; i < a.Length; i++)
            diff |= a[i] ^ b[i];
        return diff == 0;
    }

    static readonly string[] ValidPermissions = ["admin", "read", "write", "enroll", "alert", "message"];

    static void ValidatePermissions(string[] permissions) {
        if (permissions == null || permissions.Length == 0)
            throw new ArgumentException("Permissions must be a non-empty array. Allowed values: admin, read, write, enroll, alert, message.");

        foreach (string permission in permissions) {
            bool valid = false;
            foreach (string allowed in ValidPermissions) {
                if (allowed == permission) { valid = true; break; }
            }
            if (!valid)
                throw new ArgumentException($"Unknown permission '{permission}'. Allowed values: admin, read, write, enroll, alert, message.");
        }

        string standalone = permissions.Length > 1 ? permissions.FirstOrDefault(permission => permission is "alert" or "message") : null;
        if (standalone != null)
            throw new ArgumentException($"The {standalone} permission stands alone, it cannot be combined with another one.");
    }

    /// <inheritdoc />
    public string GenerateFullKey() => $"{keyGenerator.GenerateKey(2)}.{keyGenerator.GenerateKey(4)}";

    /// <inheritdoc />
    public async Task<ApiKeyDetails> CreateApiKey(ApiKeyParameters apiKey, long? callerId) {
        ValidatePermissions(apiKey.Permissions);
        DateTime? expiresAt = apiKey.ExpiresAt is { Kind: DateTimeKind.Unspecified } unzoned
            ? DateTime.SpecifyKind(unzoned, DateTimeKind.Utc)
            : apiKey.ExpiresAt?.ToUniversalTime();
        if (expiresAt <= DateTime.UtcNow)
            throw new ArgumentException("expiresAt must lie in the future.");
        if (apiKey.UserId is not { } userId)
            throw new ArgumentException("userId is required, a key without a user can never authenticate.");
        if (await database.Load<User>(DB.Count()).Where(u => u.Id == userId).ExecuteScalarAsync<long>() == 0)
            throw new NotFoundException<User>(userId);
        return await InsertKey(userId, apiKey.Permissions, GenerateFullKey(), null, expiresAt: expiresAt, createdBy: callerId);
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

        string keyId = KeyIdOf(fullKey);
        using Transaction transaction = database.Transaction();
        await SchemaLock.AcquireAsync(database, transaction);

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
            ApiKeyId = key.Id.Value,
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

    async Task<ApiKeyDetails> InsertUserWithKey(string name, string email, string[] permissions, string fullKey, Transaction transaction) =>
        await InsertKey(await InsertUser(name, email, transaction), permissions, fullKey, transaction);

    Task<long> InsertUser(string name, string email, Transaction transaction) =>
        database.Insert<User>()
                .Columns(u => u.Name, u => u.Email, u => u.Enabled, u => u.CreatedAt)
                .Values(name, email, true, DateTime.UtcNow)
                .ReturnID()
                .ExecuteAsync(transaction);

    /// <inheritdoc />
    public async Task<EnrollmentDetails> CreateEnrollment(EnrollmentParameters enrollment, long? callerId, bool isAdmin) {
        bool newUser = !string.IsNullOrWhiteSpace(enrollment.Name);
        if (newUser == enrollment.UserId.HasValue)
            throw new ArgumentException("An enrollment needs either the name of a new user or the id of an existing one.");

        string[] permissions = enrollment.Permissions ?? ["read", "write"];
        ValidatePermissions(permissions);
        if (permissions.Contains("admin"))
            throw new ArgumentException("An enrollment never grants admin permission.");
        if (!isAdmin && !newUser)
            throw new AuthorizationFailedException("Only an admin may enroll an existing user");
        if (!isAdmin && (permissions.Contains("enroll") || !permissions.Contains("read")))
            throw new AuthorizationFailedException("Only an admin may enroll with permissions other than read, or read and write");

        string token = GenerateFullKey();
        DateTime expiresAt = DateTime.UtcNow + EnrollmentLifetime;
        EnrollmentDetails details = await units.RunAsync(async transaction => {
            await SchemaLock.AcquireAsync(database, transaction);
            User user = newUser
                ? await CreateEnrolledUser(enrollment.Name.Trim(), transaction)
                : await PrepareExistingUser(enrollment.UserId.Value, transaction);
            ApiKeyDetails row = await InsertKey(user.Id, permissions, token, transaction, expiresAt);
            return new EnrollmentDetails {
                ApiKeyId = row.Id.Value,
                UserId = user.Id,
                Name = user.Name,
                Permissions = permissions,
                ExpiresAt = expiresAt,
                Token = token
            };
        });

        logger.LogInformation("event=enrollment.created apiKeyId={ApiKeyId} tokenKeyId={TokenKeyId} userId={UserId} createdBy={CreatedBy} permissions={Permissions} expiresAt={ExpiresAt:O}",
            details.ApiKeyId, KeyIdOf(token), details.UserId, callerId, string.Join(",", permissions), expiresAt);
        return details;
    }

    async Task<User> CreateEnrolledUser(string name, Transaction transaction) {
        await foreach (User existing in database.Load<User>(u => u.Id, u => u.Name).ExecuteEntitiesAsync(transaction))
            if (string.Equals(existing.Name?.Trim(), name, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"A user with this name already exists, its id is {existing.Id}.");
        return new() { Id = await InsertUser(name, null, transaction), Name = name };
    }

    async Task<User> PrepareExistingUser(long userId, Transaction transaction) {
        User user = await database.Load<User>().Where(u => u.Id == userId).ExecuteEntityAsync(transaction);
        if (user == null)
            throw new NotFoundException<User>(userId);
        if (await HoldsAnyAdminPermission(user, transaction))
            throw new ArgumentException("A user holding admin permission on the account or on any key which has not ended, disabled ones included, cannot be enrolled.");
        await database.Delete<ApiKey>().Where(k => k.UserId == userId && k.EnrollmentExpiresAt != null).ExecuteAsync(transaction);
        return user;
    }

    async Task<bool> HoldsAnyAdminPermission(User user, Transaction transaction) {
        if (UserService.GrantsAdmin(user.Permissions))
            return true;
        DateTime now = DateTime.UtcNow;
        await foreach (ApiKey key in database.Load<ApiKey>(k => k.Permissions).Where(k => k.UserId == user.Id && (k.ExpiresAt == null || k.ExpiresAt > now)).ExecuteEntitiesAsync(transaction))
            if (UserService.GrantsAdmin(key.Permissions))
                return true;
        return false;
    }

    /// <inheritdoc />
    public async Task<RedemptionDetails> RedeemEnrollment(RedemptionParameters redemption) {
        RequireKeyFormat(redemption.Key);
        if (!ApiKeyFormat.Matches(redemption.Token))
            throw RefuseRedemption("malformed", null);

        string tokenId = KeyIdOf(redemption.Token);
        string keyId = KeyIdOf(redemption.Key);
        await LoadRedeemable(redemption.Token, tokenId, null);
        (RedemptionDetails details, long rowId, long removed) = await units.RunAsync(async work => {
            await SchemaLock.AcquireAsync(database, work.Transaction);
            (ApiKey row, User user) = await LoadRedeemable(redemption.Token, tokenId, work.Transaction);
            await RequireFreeKeyId(keyId, work.Transaction);

            byte[] keyHash = ComputeHmac(redemption.Key);
            DateTime now = DateTime.UtcNow;
            long changed = await database.Update<ApiKey>()
                                         .Set(k => k.KeyId == keyId, k => k.KeyHash == keyHash, k => k.Enabled == true, k => k.EnrollmentExpiresAt == null)
                                         .Where(k => k.Id == row.Id && k.UserId == row.UserId && k.Permissions == row.Permissions
                                                     && k.EnrollmentExpiresAt != null && (k.ExpiresAt == null || k.ExpiresAt > now))
                                         .ExecuteAsync(work.Transaction);
            if (changed == 0)
                throw RefuseRedemption("changed_meanwhile", tokenId);

            long others = await database.Delete<ApiKey>().Where(k => k.UserId == user.Id && k.Id != row.Id).ExecuteAsync(work.Transaction);
            work.RecordAuthority(userId: user.Id);
            return (new RedemptionDetails { UserId = user.Id, Name = user.Name, Permissions = BuildDetails(row).Permissions }, row.Id, others);
        }, serializable: false);

        logger.LogInformation("event=enrollment.redeemed apiKeyId={ApiKeyId} tokenKeyId={TokenKeyId} userId={UserId} keyId={KeyId} removedKeys={RemovedKeys}",
            rowId, tokenId, details.UserId, keyId, removed);
        return details;
    }

    /// <inheritdoc />
    public async Task<ReleaseDetails> CreateRelease(string keyId, long? callerId) {
        ApiKey row = await database.Load<ApiKey>().Where(k => k.KeyId == keyId).ExecuteEntityAsync();
        if (row == null)
            throw new NotFoundException<ApiKey>(keyId);
        if (row.UserId == callerId)
            throw new AuthorizationFailedException("A key of your own user cannot be released by you.");
        User user = await database.Load<User>().Where(u => u.Id == row.UserId).ExecuteEntityAsync();
        if (!IsUsable(row, user))
            throw new ArgumentException("A disabled or expired key, or a key of a disabled user, cannot be exchanged.");
        string obstacle = await ExchangeObstacle(row, user, null);
        if (obstacle != null)
            throw new ArgumentException(obstacle);

        long expires = DateTimeOffset.UtcNow.Add(ReleaseLifetime).ToUnixTimeSeconds();
        DateTime expiresAt = DateTimeOffset.FromUnixTimeSeconds(expires).UtcDateTime;
        logger.LogInformation("event=apikey.released apiKeyId={ApiKeyId} userId={UserId} keyId={KeyId} releasedBy={ReleasedBy} expiresAt={ExpiresAt:O}",
            row.Id, user.Id, keyId, callerId, expiresAt);
        return new() {
            Release = SignRelease(row.Id, keyId, expires),
            ExpiresAt = expiresAt,
            KeyId = keyId,
            UserId = user.Id,
            Name = user.Name,
            Permissions = BuildDetails(row).Permissions
        };
    }

    string SignRelease(long apiKeyId, string keyId, long expires) =>
        $"{expires}-{Convert.ToHexString(ComputeHmac($"release:{apiKeyId}:{keyId}:{expires}"))}";

    bool IsRelease(string release, long apiKeyId, string keyId) {
        if (release == null)
            return false;
        int separator = release.IndexOf('-');
        if (separator < 0 || !long.TryParse(release.AsSpan(0, separator), NumberStyles.None, CultureInfo.InvariantCulture, out long expires))
            return false;
        return ConstantTimeEquals(Encoding.UTF8.GetBytes(release), Encoding.UTF8.GetBytes(SignRelease(apiKeyId, keyId, expires)))
               && expires > DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    }

    static bool IsUsable(ApiKey row, User user) =>
        row.Enabled && !(row.ExpiresAt <= DateTime.UtcNow) && user is { Enabled: true };

    async Task<string> ExchangeObstacle(ApiKey row, User user, Transaction transaction) {
        string[] permissions = BuildDetails(row).Permissions;
        if (permissions is not { Length: > 0 } || permissions.Except(ExchangeablePermissions).Any())
            return "Only a key whose permissions are among read, write and enroll can be exchanged.";
        if (await HoldsAnyAdminPermission(user, transaction))
            return "No key of a user holding admin permission on the account or on any key which has not ended, disabled ones included, can be exchanged.";
        return null;
    }

    /// <inheritdoc />
    public async Task<RedemptionDetails> ExchangeKey(long apiKeyId, string presentedKeyId, ExchangeParameters exchange) {
        RequireKeyFormat(exchange.Key);
        if (!IsRelease(exchange.Release, apiKeyId, presentedKeyId))
            throw new AuthorizationFailedException("An exchange needs a valid release for this key.");
        string keyId = KeyIdOf(exchange.Key);
        RedemptionDetails details = await units.RunAsync(async work => {
            await SchemaLock.AcquireAsync(database, work.Transaction);
            ApiKey row = await database.Load<ApiKey>().Where(k => k.Id == apiKeyId).ExecuteEntityAsync(work.Transaction);
            if (row == null || row.KeyId != presentedKeyId)
                throw RefuseExchange();
            User user = await database.Load<User>().Where(u => u.Id == row.UserId).ExecuteEntityAsync(work.Transaction);
            if (!IsUsable(row, user))
                throw RefuseExchange();
            string obstacle = await ExchangeObstacle(row, user, work.Transaction);
            if (obstacle != null)
                throw new AuthorizationFailedException(obstacle);
            await RequireFreeKeyId(keyId, work.Transaction);

            byte[] keyHash = ComputeHmac(exchange.Key);
            DateTime now = DateTime.UtcNow;
            long changed = await database.Update<ApiKey>()
                                         .Set(k => k.KeyId == keyId, k => k.KeyHash == keyHash)
                                         .Where(k => k.Id == row.Id && k.KeyId == presentedKeyId && k.Permissions == row.Permissions
                                                     && k.Enabled == true && (k.ExpiresAt == null || k.ExpiresAt > now))
                                         .ExecuteAsync(work.Transaction);
            if (changed == 0)
                throw RefuseExchange();

            work.RecordAuthority(keyId: row.Id);
            return new RedemptionDetails { UserId = user.Id, Name = user.Name, Permissions = BuildDetails(row).Permissions };
        }, serializable: false);

        logger.LogInformation("event=apikey.exchanged apiKeyId={ApiKeyId} userId={UserId} oldKeyId={OldKeyId} keyId={KeyId}",
            apiKeyId, details.UserId, presentedKeyId, keyId);
        return details;
    }

    static AuthenticationFailedException RefuseExchange() => new("The API key is no longer eligible for an exchange.");

    static void RequireKeyFormat(string key) {
        if (!ApiKeyFormat.Matches(key))
            throw new ArgumentException("The key must hold 12 characters of [A-Z0-9], a dot and 24 characters of [A-Z0-9].");
    }

    async Task RequireFreeKeyId(string keyId, Transaction transaction) {
        if (await database.Load<ApiKey>(DB.Count()).Where(k => k.KeyId == keyId).ExecuteScalarAsync<long>(transaction) > 0)
            throw new ArgumentException("The key id is already taken, make another key.");
    }

    async Task<(ApiKey Row, User User)> LoadRedeemable(string token, string tokenId, Transaction transaction) {
        ApiKey row = await database.Load<ApiKey>().Where(k => k.KeyId == tokenId).ExecuteEntityAsync(transaction);
        if (row == null || !ConstantTimeEquals(ComputeHmac(token), row.KeyHash))
            throw RefuseRedemption("unknown", tokenId);
        if (row.EnrollmentExpiresAt == null)
            throw RefuseRedemption("not_an_enrollment", tokenId);
        if (row.EnrollmentExpiresAt <= DateTime.UtcNow)
            throw RefuseRedemption("expired", tokenId);
        if (row.ExpiresAt <= DateTime.UtcNow)
            throw RefuseRedemption("key_expired", tokenId);

        User user = await database.Load<User>().Where(u => u.Id == row.UserId).ExecuteEntityAsync(transaction);
        if (user == null || !user.Enabled)
            throw RefuseRedemption("disabled_user", tokenId);
        if (await HoldsAnyAdminPermission(user, transaction))
            throw RefuseRedemption("admin", tokenId);
        return (row, user);
    }

    AuthenticationFailedException RefuseRedemption(string reason, string tokenId) {
        logger.LogWarning("event=enrollment.refused reason={Reason} tokenKeyId={TokenKeyId}", reason, tokenId);
        return new("The enrollment token is not valid");
    }

    static string KeyIdOf(string fullKey) => fullKey[..fullKey.IndexOf('.')];

    async Task<ApiKeyDetails> InsertKey(long userId, string[] permissions, string fullKey, Transaction transaction, DateTime? enrollmentExpiresAt = null, DateTime? expiresAt = null, long? createdBy = null) {
        string keyId = KeyIdOf(fullKey);
        DateTime now = DateTime.UtcNow;
        bool enabled = enrollmentExpiresAt == null;

        long id = await database.Insert<ApiKey>()
                                .Columns(k => k.UserId, k => k.KeyId, k => k.KeyHash, k => k.Permissions, k => k.Enabled, k => k.CreatedAt, k => k.ExpiresAt, k => k.EnrollmentExpiresAt)
                                .Values(userId, keyId, ComputeHmac(fullKey), Json.WriteString(permissions), enabled, now, expiresAt, enrollmentExpiresAt)
                                .ReturnID()
                                .ExecuteAsync(transaction);

        if (enabled)
            logger.LogInformation("event=apikey.created keyId={KeyId} userId={UserId} createdBy={CreatedBy} permissions={Permissions} expiresAt={ExpiresAt:O}",
                keyId, userId, createdBy, string.Join(",", permissions), expiresAt);

        return new() {
            Id = id,
            KeyId = keyId,
            Permissions = permissions,
            Enabled = enabled,
            CreatedAt = now,
            ExpiresAt = expiresAt,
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
            mapper.EntitiesFromOperation(mapper.CreateOperation(database, filter.Fields), filter.Fields),
            () => mapper.CreateOperation(database, DB.Count()).ExecuteScalarAsync<long>(),
            filter.Continue
        );
    }

    /// <inheritdoc />
    public async Task<ApiKeyDetails> UpdateApiKey(long keyId, long? callerId, params PatchOperation[] patches) {
        (ApiKey previous, ApiKey current) = await units.RunAsync(async work => {
            ApiKey before = await database.Load<ApiKey>(key => key.KeyId, key => key.UserId, key => key.Enabled, key => key.Permissions, key => key.ExpiresAt)
                .Where(key => key.Id == keyId).ExecuteEntityAsync(work.Transaction);
            if (await database.Update<ApiKey>().Patch(patches).Where(key => key.Id == keyId).ExecuteAsync(work.Transaction) == 0)
                throw new NotFoundException<ApiKey>(keyId);
            ApiKey after = await database.Load<ApiKey>(key => key.UserId, key => key.Enabled, key => key.Permissions, key => key.ExpiresAt, key => key.EnrollmentExpiresAt)
                .Where(key => key.Id == keyId).ExecuteEntityAsync(work.Transaction);
            if (after.Enabled && after.EnrollmentExpiresAt != null)
                throw new ArgumentException("A waiting enrollment cannot be enabled, only its redemption turns it into a key.");
            if (patches.Any(patch => string.Equals(patch.Path, "/userId", StringComparison.OrdinalIgnoreCase))
                && await database.Load<User>(DB.Count()).Where(u => u.Id == after.UserId).ExecuteScalarAsync<long>(work.Transaction) == 0)
                throw new NotFoundException<User>(after.UserId);
            if (after.Permissions != "[]" && patches.Any(patch => string.Equals(patch.Path, "/permissions", StringComparison.OrdinalIgnoreCase)))
                ValidatePermissions(BuildDetails(after).Permissions);
            if (before.UserId != after.UserId || before.Enabled != after.Enabled || before.Permissions != after.Permissions || before.ExpiresAt != after.ExpiresAt)
                work.RecordAuthority(keyId: keyId);
            return (before, after);
        }, serializable: false);

        logger.LogInformation("event=apikey.updated apiKeyId={ApiKeyId} keyId={KeyId} userId={UserId} previousUserId={PreviousUserId} updatedBy={UpdatedBy} properties={Properties}",
            keyId, previous.KeyId, current.UserId, previous.UserId, callerId, string.Join(",", patches.Select(patch => patch.Path)));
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
        DateTime now = DateTime.UtcNow;
        IAsyncEnumerable<ApiKey> keys = database.Load<ApiKey>()
                                                .Where(k => k.Enabled == true && (k.ExpiresAt == null || k.ExpiresAt > now))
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
