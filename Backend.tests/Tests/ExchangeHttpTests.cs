using System.Net;
using System.Security.Cryptography;
using System.Text;
using Backend.Errors.Exceptions;
using Backend.Models.Auth;
using Backend.Models.Users;
using Backend.tests.Fixtures;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>Checks the exchange of the calling api key over HTTP with authentication enabled.</summary>
[TestFixture, Parallelizable]
public class ExchangeHttpTests {
    const string NoRelease = "An exchange needs a valid release for this key.";
    const string OtherRight = "Only a key whose permissions are among read, write and enroll can be exchanged.";

    static void AssertStatus((HttpStatusCode Status, string Body) answer, HttpStatusCode expected) =>
        Assert.That(answer.Status, Is.EqualTo(expected), answer.Body);

    static string ErrorText((HttpStatusCode Status, string Body) answer) => Json.Read<ErrorResponse>(answer.Body).Text;

    static Task<ApiKey> Row(EnrollmentFixture fixture, long apiKeyId) => fixture.Database.Load<ApiKey>().Where(k => k.Id == apiKeyId).ExecuteEntityAsync();

    static byte[] Fingerprint(string text) {
        using HMACSHA256 hmac = new(Encoding.UTF8.GetBytes(JwtAuthFixture.TestPepper));
        return hmac.ComputeHash(Encoding.UTF8.GetBytes(text));
    }

    static string Signed(long apiKeyId, string keyId, DateTimeOffset expiresAt) {
        long expires = expiresAt.ToUnixTimeSeconds();
        return $"{expires}-{Convert.ToHexString(Fingerprint($"release:{apiKeyId}:{keyId}:{expires}"))}";
    }

    static string NodeStreamPath(EnrollmentFixture fixture) =>
        Rest.PathQuery(new QueryParameters("rootNodeId", fixture.Feed.RootId), TestSetup.BaseUrl, "api", "v1", "nodechanges");

    static string InboxStreamPath() => Rest.Path(TestSetup.BaseUrl, "api", "v1", "messagechanges");

    [Test, Parallelizable]
    public async Task Exchange_NewKeyWorks_OldKeyIsRefused([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        string old = fixture.Feed.Key.PlaintextKey;
        string key = EnrollmentFixture.NewKey();

        (HttpStatusCode Status, string Body) answer = await fixture.Exchange(old, key, await fixture.ReleaseFor(old));

        AssertStatus(answer, HttpStatusCode.OK);
        RedemptionDetails details = Json.Read<RedemptionDetails>(answer.Body);
        Assert.That(details.UserId, Is.EqualTo(fixture.Feed.OwnerId));
        Assert.That(details.Name, Is.EqualTo("fixture-user"));
        Assert.That(details.Permissions, Is.EquivalentTo(new[] { "read", "write" }));
        Assert.That(answer.Body, Does.Not.Contain(key[13..]).And.Not.Contain(old[13..]));
        Assert.That((await fixture.LoggedIn(key)).Id, Is.EqualTo(fixture.Feed.OwnerId));
        await fixture.AssertNoLogin(old);
    }

    [Test, Parallelizable]
    public async Task Exchange_KeepsRowUserPermissionsAndExpiry([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        ApiKeyDetails old = await fixture.Feed.AddKeyAsync(fixture.Feed.OwnerId, ["read", "enroll"]);
        DateTime expiry = DateTime.UtcNow.AddDays(3);
        AssertStatus(await fixture.Patch(Rest.Path("api", "apikeys", old.Id.ToString()), "/expiresAt", expiry), HttpStatusCode.OK);
        ApiKey before = await Row(fixture, old.Id!.Value);
        Assert.That(before.ExpiresAt, Is.Not.Null);
        long count = await fixture.CountKeys(fixture.Feed.OwnerId);
        string key = EnrollmentFixture.NewKey();

        AssertStatus(await fixture.Exchange(old.PlaintextKey, key, await fixture.ReleaseFor(old.PlaintextKey)), HttpStatusCode.OK);

        ApiKey after = await Row(fixture, old.Id!.Value);
        Assert.That(after.KeyId, Is.EqualTo(key[..12]));
        Assert.That(after.UserId, Is.EqualTo(before.UserId));
        Assert.That(after.Permissions, Is.EqualTo(before.Permissions));
        Assert.That(after.ExpiresAt, Is.EqualTo(before.ExpiresAt));
        Assert.That(after.Enabled, Is.True);
        Assert.That(after.CreatedAt, Is.EqualTo(before.CreatedAt));
        Assert.That(await fixture.CountKeys(fixture.Feed.OwnerId), Is.EqualTo(count));
        Assert.That((await fixture.LoggedIn(key)).Permissions, Is.EquivalentTo(new[] { "read", "enroll" }));
    }

    [Test, Parallelizable]
    public async Task Exchange_LeavesOtherKeysOfTheUserAlone([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        ApiKeyDetails other = await fixture.Feed.AddKeyAsync(fixture.Feed.OwnerId, ["read", "write"]);
        ApiKey before = await Row(fixture, other.Id!.Value);
        Assert.That(before.Permissions, Is.EqualTo((await Row(fixture, fixture.Feed.Key.Id!.Value)).Permissions));
        string old = fixture.Feed.Key.PlaintextKey;

        AssertStatus(await fixture.Exchange(old, EnrollmentFixture.NewKey(), await fixture.ReleaseFor(old)), HttpStatusCode.OK);

        ApiKey after = await Row(fixture, other.Id!.Value);
        Assert.That(after.KeyId, Is.EqualTo(before.KeyId));
        Assert.That(after.KeyHash, Is.EqualTo(before.KeyHash));
        await fixture.LoggedIn(other.PlaintextKey);
    }

    [Test, Parallelizable]
    public async Task Exchange_WithoutRelease_IsRefusedAndOldKeyStays(
        [Values] bool postgres,
        [Values(null, "", "1-", "no release at all")] string? release) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        string old = fixture.Feed.Key.PlaintextKey;
        string key = EnrollmentFixture.NewKey();

        (HttpStatusCode Status, string Body) answer = await fixture.Exchange(old, key, release);

        AssertStatus(answer, HttpStatusCode.Forbidden);
        Assert.That(ErrorText(answer), Is.EqualTo(NoRelease));
        await fixture.LoggedIn(old);
        await fixture.AssertNoLogin(key);
    }

    [Test, Parallelizable]
    [Description("The release is checked before the database lock, so a key without a release cannot wait on it.")]
    public async Task Exchange_WithoutReleaseWhileTheLockIsHeld_IsRefusedWithoutWaiting() {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(true);
        string old = fixture.Feed.Key.PlaintextKey;
        string release = await fixture.ReleaseFor(old);
        using Transaction holder = fixture.Database.Transaction();
        await fixture.Database.DBClient.NonQueryAsync(holder, "SELECT pg_advisory_xact_lock(1145656911,34331)");

        (HttpStatusCode Status, string Body) answer = await fixture.Exchange(old, EnrollmentFixture.NewKey(), null).WaitAsync(TimeSpan.FromSeconds(10));

        AssertStatus(answer, HttpStatusCode.Forbidden);
        Assert.That(ErrorText(answer), Is.EqualTo(NoRelease));
        Task<(HttpStatusCode Status, string Body)> released = Task.Run(() => fixture.Exchange(old, EnrollmentFixture.NewKey(), release));
        await LockWaiterOrCompletion(fixture, released);
        Assert.That(released.IsCompleted, Is.False);
        holder.Rollback();
        AssertStatus(await released.WaitAsync(TimeSpan.FromSeconds(10)), HttpStatusCode.OK);
    }

    static async Task LockWaiterOrCompletion(EnrollmentFixture fixture, Task exchange) {
        const string Waiters = "SELECT count(*) FROM pg_locks WHERE locktype='advisory' AND NOT granted AND database=(SELECT oid FROM pg_database WHERE datname=current_database())";
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (!exchange.IsCompleted && fixture.Feed.PostgresScalar<long>(Waiters, []) == 0) {
            Assert.That(DateTime.UtcNow, Is.LessThan(deadline), "the exchange neither waited for the lock nor completed");
            await Task.Delay(20);
        }
    }

    [Test, Parallelizable]
    [Description("An issued alert key gets no release, and a validly signed one does not exchange it.")]
    public async Task Release_AndExchange_IssuedAlertKey_IsRefused([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        ApiKeyDetails alert = await fixture.Feed.AddKeyAsync(await fixture.Feed.AddUserAsync(), ["alert"]);
        string release = Signed(alert.Id!.Value, alert.KeyId, DateTimeOffset.UtcNow.AddMinutes(5));
        string key = EnrollmentFixture.NewKey();

        (HttpStatusCode Status, string Body) released = await fixture.Release(fixture.AdminKey, alert.KeyId);
        (HttpStatusCode Status, string Body) exchanged = await fixture.Exchange(alert.PlaintextKey, key, release);
        AuthorizationFailedException refused = Assert.ThrowsAsync<AuthorizationFailedException>(() =>
            fixture.Feed.Keys.ExchangeKey(alert.Id!.Value, alert.KeyId, new ExchangeParameters { Key = key, Release = release }))!;

        AssertStatus(released, HttpStatusCode.BadRequest);
        Assert.That(ErrorText(released), Is.EqualTo(OtherRight));
        AssertStatus(exchanged, HttpStatusCode.Forbidden);
        Assert.That(exchanged.Body, Does.Contain("authorization_missingscope"));
        Assert.That(refused.Message, Is.EqualTo(OtherRight));
        Assert.That((await Row(fixture, alert.Id!.Value)).KeyId, Is.EqualTo(alert.KeyId));
        await fixture.AssertNoLogin(key);
    }

    [Test, Parallelizable]
    public async Task Exchange_ReleaseOfAnotherKey_IsRefused([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        string old = fixture.Feed.Key.PlaintextKey;
        ApiKeyDetails other = await fixture.Feed.AddKeyAsync(fixture.Feed.OwnerId, ["read", "write"]);
        string foreign = await fixture.ReleaseFor(other.PlaintextKey);
        string key = EnrollmentFixture.NewKey();

        (HttpStatusCode Status, string Body) answer = await fixture.Exchange(old, key, foreign);

        AssertStatus(answer, HttpStatusCode.Forbidden);
        Assert.That(ErrorText(answer), Is.EqualTo(NoRelease));
        await fixture.LoggedIn(old);
        await fixture.AssertNoLogin(key);
        AssertStatus(await fixture.Exchange(other.PlaintextKey, key, foreign), HttpStatusCode.OK);
    }

    [Test, Parallelizable]
    public async Task Exchange_ExpiredOrAlteredRelease_IsRefused(
        [Values] bool postgres,
        [Values("expired", "extended", "signature", "other_row", "other_key_id")] string source) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        ApiKeyDetails old = fixture.Feed.Key;
        DateTimeOffset valid = DateTimeOffset.UtcNow.AddMinutes(5);
        string good = Signed(old.Id!.Value, old.KeyId, valid);
        string release = source switch {
            "expired" => Signed(old.Id!.Value, old.KeyId, DateTimeOffset.UtcNow.AddSeconds(-1)),
            "extended" => $"{valid.ToUnixTimeSeconds() + 60}{good[good.IndexOf('-')..]}",
            "signature" => good[..^1] + (good[^1] == '0' ? '1' : '0'),
            "other_row" => Signed(old.Id!.Value + 1000, old.KeyId, valid),
            _ => Signed(old.Id!.Value, EnrollmentFixture.NewKey()[..12], valid)
        };
        string key = EnrollmentFixture.NewKey();

        (HttpStatusCode Status, string Body) answer = await fixture.Exchange(old.PlaintextKey, key, release);

        AssertStatus(answer, HttpStatusCode.Forbidden);
        Assert.That(ErrorText(answer), Is.EqualTo(NoRelease));
        await fixture.AssertNoLogin(key);
        AssertStatus(await fixture.Exchange(old.PlaintextKey, key, good), HttpStatusCode.OK);
    }

    [Test, Parallelizable]
    public async Task Exchange_ReleaseAfterUse_IsRefused([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        string old = fixture.Feed.Key.PlaintextKey;
        string release = await fixture.ReleaseFor(old);
        string key = EnrollmentFixture.NewKey();
        AssertStatus(await fixture.Exchange(old, key, release), HttpStatusCode.OK);
        string again = EnrollmentFixture.NewKey();

        (HttpStatusCode Status, string Body) answer = await fixture.Exchange(key, again, release);

        AssertStatus(answer, HttpStatusCode.Forbidden);
        Assert.That(ErrorText(answer), Is.EqualTo(NoRelease));
        await fixture.LoggedIn(key);
        await fixture.AssertNoLogin(again);
    }

    [Test, Parallelizable]
    public async Task Exchange_TwoReleasesForOneKey_AllowOneExchange([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        ApiKeyDetails old = fixture.Feed.Key;
        string first = await fixture.ReleaseFor(old.PlaintextKey);
        string second = Signed(old.Id!.Value, old.KeyId, DateTimeOffset.UtcNow.AddMinutes(5));
        Assert.That(second, Is.Not.EqualTo(first));
        string key = EnrollmentFixture.NewKey();

        AssertStatus(await fixture.Exchange(old.PlaintextKey, key, first), HttpStatusCode.OK);

        AssertStatus(await fixture.Exchange(old.PlaintextKey, EnrollmentFixture.NewKey(), second), HttpStatusCode.Unauthorized);
        AssertStatus(await fixture.Exchange(key, EnrollmentFixture.NewKey(), second), HttpStatusCode.Forbidden);
        await fixture.LoggedIn(key);
    }

    [Test, Parallelizable]
    public async Task Exchange_WithoutApiKeyLogin_IsRefused([Values] bool authEnabled) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(false, authEnabled);
        string release = await fixture.ReleaseFor(fixture.Feed.Key.PlaintextKey);
        string key = EnrollmentFixture.NewKey();
        string token = fixture.Feed.Host.MintToken(userId: fixture.Feed.OwnerId);

        AssertStatus(await fixture.Exchange(null, key, release), HttpStatusCode.Unauthorized);
        AssertStatus(await fixture.Exchange(token, key, release), HttpStatusCode.Unauthorized);

        string keyId = key[..12];
        Assert.That(await fixture.Database.Load<ApiKey>(DB.Count()).Where(k => k.KeyId == keyId).ExecuteScalarAsync<long>(), Is.Zero);
    }

    [Test, Parallelizable]
    public async Task Exchange_InvalidOrTakenKey_IsRefusedAndOldKeySurvives(
        [Values] bool postgres,
        [Values("malformed", "missing", "taken", "own")] string source) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        string old = fixture.Feed.Key.PlaintextKey;
        ApiKeyDetails other = await fixture.Feed.AddKeyAsync(fixture.Feed.OwnerId, ["read"]);
        string? key = source switch {
            "malformed" => EnrollmentFixture.NewKey() + "X",
            "missing" => null,
            "taken" => EnrollmentFixture.NewKey(other.KeyId),
            _ => EnrollmentFixture.NewKey(fixture.Feed.Key.KeyId)
        };

        (HttpStatusCode Status, string Body) answer = await fixture.Exchange(old, key, await fixture.ReleaseFor(old));

        AssertStatus(answer, HttpStatusCode.BadRequest);
        Assert.That(ErrorText(answer), source is "taken" or "own"
            ? Is.EqualTo("The key id is already taken, make another key.")
            : Does.StartWith("The key must hold"));
        await fixture.LoggedIn(old);
        await fixture.LoggedIn(other.PlaintextKey);
    }

    [Test, Parallelizable]
    public async Task Exchange_Concurrent_OneWins([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        string old = fixture.Feed.Key.PlaintextKey;
        string release = await fixture.ReleaseFor(old);
        string[] keys = Enumerable.Range(0, 6).Select(_ => EnrollmentFixture.NewKey()).ToArray();

        (HttpStatusCode Status, string Body)[] answers = await Task.WhenAll(keys.Select(key => Task.Run(() => fixture.Exchange(old, key, release))));

        Assert.That(answers.Count(answer => answer.Status == HttpStatusCode.OK), Is.EqualTo(1));
        for (int i = 0; i < keys.Length; i++) {
            if (answers[i].Status == HttpStatusCode.OK) {
                await fixture.LoggedIn(keys[i]);
            } else {
                AssertStatus(answers[i], HttpStatusCode.Unauthorized);
                await fixture.AssertNoLogin(keys[i]);
            }
        }
        await fixture.AssertNoLogin(old);
    }

    [Test, Parallelizable]
    public async Task Exchange_SameNewKeyFromSeveralUsers_IsStoredOnce([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        List<string> old = [];
        for (int i = 0; i < 4; i++)
            old.Add(await fixture.AddKeyAsync(await fixture.Feed.AddUserAsync(), "read"));

        for (int round = 0; round < 3; round++) {
            string key = EnrollmentFixture.NewKey();
            string keyId = key[..12];
            List<string> releases = [];
            foreach (string bearer in old)
                releases.Add(await fixture.ReleaseFor(bearer));

            (HttpStatusCode Status, string Body)[] answers = await Task.WhenAll(old.Select((bearer, i) => Task.Run(() => fixture.Exchange(bearer, key, releases[i]))));

            Assert.That(answers.Count(answer => answer.Status == HttpStatusCode.OK), Is.EqualTo(1));
            Assert.That(await fixture.Database.Load<ApiKey>(DB.Count()).Where(k => k.KeyId == keyId).ExecuteScalarAsync<long>(), Is.EqualTo(1));
            for (int i = 0; i < old.Count; i++) {
                if (answers[i].Status == HttpStatusCode.OK) {
                    old[i] = key;
                } else {
                    AssertStatus(answers[i], HttpStatusCode.BadRequest);
                }
                await fixture.LoggedIn(old[i]);
            }
        }
    }

    [Test, Parallelizable]
    [Description("A caller which logged in before another exchange committed cannot swap the key again.")]
    public async Task ExchangeKey_RowNoLongerHoldsThePresentedKey_IsRefused([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        string release = await fixture.ReleaseFor(fixture.Feed.Key.PlaintextKey);
        string key = EnrollmentFixture.NewKey();
        AssertStatus(await fixture.Exchange(fixture.Feed.Key.PlaintextKey, key, release), HttpStatusCode.OK);
        string late = EnrollmentFixture.NewKey();

        Assert.ThrowsAsync<AuthenticationFailedException>(() =>
            fixture.Feed.Keys.ExchangeKey(fixture.Feed.Key.Id!.Value, fixture.Feed.Key.KeyId, new ExchangeParameters { Key = late, Release = release }));

        await fixture.LoggedIn(key);
        await fixture.AssertNoLogin(late);
    }

    [Test, Parallelizable]
    [Description("A key or user which lost its eligibility after the login is not exchanged.")]
    public async Task ExchangeKey_DisabledOrExpiredSinceLogin_IsRefused(
        [Values] bool postgres,
        [Values("key", "expired", "user")] string source) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        ApiKeyDetails old = fixture.Feed.Key;
        string release = await fixture.ReleaseFor(old.PlaintextKey);
        (HttpStatusCode Status, string Body) changed = source switch {
            "key" => await fixture.Patch(Rest.Path("api", "apikeys", old.Id.ToString()), "/enabled", false),
            "expired" => await fixture.Patch(Rest.Path("api", "apikeys", old.Id.ToString()), "/expiresAt", DateTime.UtcNow.AddDays(-1)),
            _ => await fixture.Patch(Rest.Path("api", "users", fixture.Feed.OwnerId.ToString()), "/enabled", false)
        };
        AssertStatus(changed, HttpStatusCode.OK);

        Assert.ThrowsAsync<AuthenticationFailedException>(() =>
            fixture.Feed.Keys.ExchangeKey(old.Id!.Value, old.KeyId, new ExchangeParameters { Key = EnrollmentFixture.NewKey(), Release = release }));

        Assert.That((await Row(fixture, old.Id!.Value)).KeyId, Is.EqualTo(old.KeyId));
    }

    [Test, Parallelizable]
    public async Task Exchange_ClosesOpenStreams([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        string old = fixture.Feed.Key.PlaintextKey;
        string other = await fixture.AddKeyAsync(fixture.Feed.OwnerId, "read");
        string release = await fixture.ReleaseFor(old);
        await using NodeChangeFeedConnection nodes = await NodeChangeFeedConnection.OpenAsync(fixture.Feed.Host, NodeStreamPath(fixture), old);
        await using NodeChangeFeedConnection inbox = await NodeChangeFeedConnection.OpenAsync(fixture.Feed.Host, InboxStreamPath(), old);
        await using NodeChangeFeedConnection kept = await NodeChangeFeedConnection.OpenAsync(fixture.Feed.Host, NodeStreamPath(fixture), other);
        Assert.That(await nodes.Frame(), Does.StartWith("event:ready\n"));
        Assert.That(await inbox.Frame(), Does.StartWith("event:ready\n"));
        Assert.That(await kept.Frame(), Does.StartWith("event:ready\n"));

        AssertStatus(await fixture.Exchange(old, EnrollmentFixture.NewKey(), release), HttpStatusCode.OK);

        Assert.That(await nodes.Frame(), Is.EqualTo("<eof>"));
        Assert.That(await inbox.Frame(), Is.EqualTo("<eof>"));
        await fixture.Feed.MemberAsync();
        Assert.That(await kept.Frame(), Is.EqualTo("event:invalidate\ndata:{}"));
    }

    [Test, Parallelizable]
    [Description("A stream request which logged in with the old key before the exchange opens no stream after it.")]
    public async Task ExchangeKey_DuringStreamRegistration_NoStreamForTheOldKey([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        string release = await fixture.ReleaseFor(fixture.Feed.Key.PlaintextKey);
        TaskCompletionSource paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int entered = 0;
        fixture.Feed.Probe.BeforeRead = async sql => {
            if (sql.Contains("node", StringComparison.OrdinalIgnoreCase) && !sql.Contains("apikey", StringComparison.OrdinalIgnoreCase) && Interlocked.Exchange(ref entered, 1) == 0) {
                paused.SetResult();
                await resume.Task;
            }
        };
        Task<(HttpStatusCode Status, string Body)> registering = Task.Run(() => fixture.Send(HttpMethod.Get,
            Rest.PathQuery(new QueryParameters("rootNodeId", fixture.Feed.RootId), "api", "v1", "nodechanges"), fixture.Feed.Key.PlaintextKey));
        await paused.Task.WaitAsync(TimeSpan.FromSeconds(5));

        AssertStatus(await fixture.Exchange(fixture.Feed.Key.PlaintextKey, EnrollmentFixture.NewKey(), release), HttpStatusCode.OK);
        await fixture.Feed.SettleAsync();
        resume.SetResult();

        AssertStatus(await registering.WaitAsync(TimeSpan.FromSeconds(10)), HttpStatusCode.Unauthorized);
    }

    [Test, Parallelizable]
    public async Task Exchange_LogsContainNoSecret([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        string old = fixture.Feed.Key.PlaintextKey;
        string key = EnrollmentFixture.NewKey();
        string malformed = EnrollmentFixture.NewKey() + "X";
        string taken = EnrollmentFixture.NewKey(fixture.Feed.Key.KeyId);
        string refused = EnrollmentFixture.NewKey();
        long adminId = (await fixture.LoggedIn(fixture.AdminKey)).Id!.Value;
        string release = await fixture.ReleaseFor(old);

        (HttpStatusCode Status, string Body) unreadable = await fixture.Send(HttpMethod.Post, "api/apikeys/me/exchanges", old,
            "{\"release\":\"" + release + "\",\"key\":[\"" + key + "\"");
        AssertStatus(unreadable, HttpStatusCode.BadRequest);
        AssertStatus(await fixture.Exchange(old, malformed, release), HttpStatusCode.BadRequest);
        AssertStatus(await fixture.Exchange(old, taken, release), HttpStatusCode.BadRequest);
        AssertStatus(await fixture.Exchange(fixture.AdminKey, refused, release), HttpStatusCode.Forbidden);
        (HttpStatusCode Status, string Body) exchanged = await fixture.Exchange(old, key, release);
        AssertStatus(exchanged, HttpStatusCode.OK);
        AssertStatus(await fixture.Exchange(old, refused, release), HttpStatusCode.Unauthorized);
        AssertStatus(await fixture.Exchange(key, refused, release), HttpStatusCode.Forbidden);

        Assert.That(fixture.Logged("event=apikey.released", "ApiKeyId"), Is.EqualTo(new object[] { fixture.Feed.Key.Id }));
        Assert.That(fixture.Logged("event=apikey.released", "KeyId"), Is.EqualTo(new object[] { fixture.Feed.Key.KeyId }));
        Assert.That(fixture.Logged("event=apikey.released", "ReleasedBy"), Is.EqualTo(new object[] { adminId }));
        Assert.That(fixture.Logged("event=apikey.released", "ExpiresAt"), Has.Length.EqualTo(1));
        Assert.That(fixture.Logged("event=apikey.exchanged", "ApiKeyId"), Is.EqualTo(new object[] { fixture.Feed.Key.Id }));
        Assert.That(fixture.Logged("event=apikey.exchanged", "UserId"), Is.EqualTo(new object[] { fixture.Feed.OwnerId }));
        Assert.That(fixture.Logged("event=apikey.exchanged", "OldKeyId"), Is.EqualTo(new object[] { fixture.Feed.Key.KeyId }));
        Assert.That(fixture.Logged("event=apikey.exchanged", "KeyId"), Is.EqualTo(new object[] { key[..12] }));

        byte[][] fingerprints = [Fingerprint(old), Fingerprint(key)];
        Assert.That((await Row(fixture, fixture.Feed.Key.Id!.Value)).KeyHash, Is.EqualTo(fingerprints[1]));
        string[] secrets = [
            .. new[] { old, key, malformed, taken, refused, fixture.AdminKey }.Select(value => value[13..]),
            .. fingerprints.Select(Convert.ToBase64String), .. fingerprints.Select(Convert.ToHexString),
            release[(release.IndexOf('-') + 1)..]
        ];
        string log = string.Join('\n', fixture.Log.Messages.Concat(fixture.Log.Entries.SelectMany(entry => entry.Fields.Values).Select(value => value?.ToString())));
        foreach (string secret in secrets) {
            Assert.That(log, Does.Not.Contain(secret).IgnoreCase);
            Assert.That(exchanged.Body + unreadable.Body, Does.Not.Contain(secret).IgnoreCase);
        }
    }
}
