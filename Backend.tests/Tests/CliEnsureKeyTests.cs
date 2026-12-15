using System.Security.Cryptography;
using Backend.Models.Auth;
using Backend.Models.Users;
using Backend.tests.Fixtures;
using Microsoft.Data.Sqlite;
using NUnit.Framework;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Info;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>
/// runs the built backend executable with the ensure-key verb and checks exit code, output, key file and database
/// </summary>
[TestFixture, Parallelizable]
public class CliEnsureKeyTests {
    const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
    const string ValidKey = "ABCDEFGHIJKL.ABCDEFGHIJKLMNOPQRSTUVWX";

    static string NewKey(string? keyId = null) => $"{keyId ?? RandomNumberGenerator.GetString(Alphabet, 12)}.{RandomNumberGenerator.GetString(Alphabet, 24)}";

    static string Secret(string fullKey) => fullKey[(fullKey.IndexOf('.') + 1)..];

    static string DatabasePath(TemporaryDirectory directory) => Path.Combine(directory.Path, "divoid.db3");

    static string KeyPath(TemporaryDirectory directory) => Path.Combine(directory.Path, "divoid.key");

    static string[] Arguments(TemporaryDirectory directory, string name = "processor", string permissions = "read,write") =>
        ["--name", name, "--permissions", permissions, "--key-file", KeyPath(directory)];

    static Task<CliResult> Run(TemporaryDirectory directory, string[] arguments, Action<IDictionary<string, string?>>? configure = null) =>
        CliProcess.RunAsync(["ensure-key", .. arguments], environment => {
            environment["Database__Type"] = "Sqlite";
            environment["Database__Source"] = DatabasePath(directory);
            environment["DIVOID_KEY_PEPPER"] = JwtAuthFixture.TestPepper;
            configure?.Invoke(environment);
        });

    static SqliteConnection Open(TemporaryDirectory directory) {
        SqliteConnection connection = new($"Data Source={DatabasePath(directory)};Pooling=False");
        connection.Open();
        return connection;
    }

    static IEntityManager Entities(SqliteConnection connection) => new EntityManager(ClientFactory.Create(connection, new SQLiteInfo()));

    static async Task<T> WithDatabase<T>(TemporaryDirectory directory, Func<IEntityManager, Task<T>> operation) {
        await using SqliteConnection connection = Open(directory);
        return await operation(Entities(connection));
    }

    static Task<(long Users, long Keys)> CountRows(TemporaryDirectory directory) => WithDatabase(directory, async database =>
        (await database.Load<User>(DB.Count()).ExecuteScalarAsync<long>(), await database.Load<ApiKey>(DB.Count()).ExecuteScalarAsync<long>()));

    static async Task<EnsureKeyReceipt> Create(TemporaryDirectory directory, string key, string name = "processor") {
        await File.WriteAllTextAsync(KeyPath(directory), key + "\n");
        CliResult result = await Run(directory, Arguments(directory, name));
        Assert.That(result.ExitCode, Is.Zero, result.StdErr);
        return Json.Read<EnsureKeyReceipt>(result.StdOut);
    }

    static void AssertRefused(CliResult result, string code, string secret) {
        Assert.That(result.StdErr, Does.Contain($"error: {code}:"));
        Assert.That(result.ExitCode, Is.EqualTo(2), result.StdErr);
        Assert.That(result.StdOut, Is.Empty);
        AssertNoSecret(result, secret);
    }

    static void AssertNoSecret(CliResult result, string secret) {
        Assert.That(result.StdOut, Does.Not.Contain(secret));
        Assert.That(result.StdErr, Does.Not.Contain(secret));
    }

    [Test, Parallelizable]
    public async Task EnsureKey_FreshDatabase_CreatesKeyThatAuthenticatesWithRequestedPermissions() {
        using TemporaryDirectory directory = new();
        string key = NewKey();

        EnsureKeyReceipt receipt = await Create(directory, key);

        await using SqliteConnection connection = Open(directory);
        using JwtAuthFixture server = new(Entities(connection));
        UserDetails me = await server.HttpService().Get<UserDetails>(Rest.Path(TestSetup.BaseUrl, "api", "users", "me"),
            new HttpOptions { TokenProvider = new NodeChangeTokenProvider(key) });

        Assert.Multiple(() => {
            Assert.That(receipt.Outcome, Is.EqualTo("created"));
            Assert.That(receipt.KeyId, Is.EqualTo(key[..12]));
            Assert.That(me.Id, Is.EqualTo(receipt.UserId));
            Assert.That(me.Name, Is.EqualTo("processor"));
            Assert.That(me.Permissions, Is.EquivalentTo(new[] { "read", "write" }));
        });
    }

    [Test, Parallelizable]
    public async Task EnsureKey_FreshDatabase_WritesOnlyOneJsonReceiptLineToStdout() {
        using TemporaryDirectory directory = new();
        string key = NewKey();
        await File.WriteAllTextAsync(KeyPath(directory), key);

        CliResult result = await Run(directory, Arguments(directory));

        Assert.That(result.ExitCode, Is.Zero, result.StdErr);
        Dictionary<string, object> receipt = Json.Read<Dictionary<string, object>>(result.StdOut);
        Assert.Multiple(() => {
            Assert.That(result.StdOut.TrimEnd().Split('\n'), Has.Length.EqualTo(1));
            Assert.That(receipt.Keys, Is.EquivalentTo(new[] { "outcome", "userId", "apiKeyId", "keyId", "permissions" }));
            Assert.That(receipt["outcome"], Is.EqualTo("created"));
            Assert.That(result.StdErr, Does.Contain("event=cli.ensure-key outcome=created"));
            AssertNoSecret(result, Secret(key));
        });
    }

    [Test, Parallelizable]
    public async Task EnsureKey_IdenticalRerun_VerifiesSameIdsWithoutNewRows() {
        using TemporaryDirectory directory = new();
        string key = NewKey();
        EnsureKeyReceipt first = await Create(directory, key);

        CliResult result = await Run(directory, Arguments(directory));

        Assert.That(result.ExitCode, Is.Zero, result.StdErr);
        EnsureKeyReceipt second = Json.Read<EnsureKeyReceipt>(result.StdOut);
        (long Users, long Keys) rows = await CountRows(directory);
        Assert.Multiple(() => {
            Assert.That(first.Outcome, Is.EqualTo("created"));
            Assert.That(second.Outcome, Is.EqualTo("verified"));
            Assert.That(second.UserId, Is.EqualTo(first.UserId));
            Assert.That(second.ApiKeyId, Is.EqualTo(first.ApiKeyId));
            Assert.That(second.KeyId, Is.EqualTo(first.KeyId));
            Assert.That(second.Permissions, Is.EquivalentTo(first.Permissions));
            Assert.That(rows, Is.EqualTo((1L, 1L)));
            AssertNoSecret(result, Secret(key));
        });
    }

    [Test, Parallelizable]
    public async Task EnsureKey_GenerateIfMissing_PublishesKeyFileThenRerunVerifies() {
        using TemporaryDirectory directory = new();

        CliResult created = await Run(directory, [.. Arguments(directory), "--generate-if-missing"]);
        string content = await File.ReadAllTextAsync(KeyPath(directory));
        CliResult verified = await Run(directory, Arguments(directory));

        Assert.That(created.ExitCode, Is.Zero, created.StdErr);
        Assert.That(verified.ExitCode, Is.Zero, verified.StdErr);
        EnsureKeyReceipt first = Json.Read<EnsureKeyReceipt>(created.StdOut);
        EnsureKeyReceipt second = Json.Read<EnsureKeyReceipt>(verified.StdOut);
        (long Users, long Keys) rows = await CountRows(directory);
        Assert.Multiple(() => {
            Assert.That(content, Does.Match(@"\A[A-Z0-9]{12}\.[A-Z0-9]{24}\n\z"));
            Assert.That(first.Outcome, Is.EqualTo("created"));
            Assert.That(first.KeyId, Is.EqualTo(content[..12]));
            Assert.That(second.Outcome, Is.EqualTo("verified"));
            Assert.That(second.ApiKeyId, Is.EqualTo(first.ApiKeyId));
            Assert.That(rows, Is.EqualTo((1L, 1L)));
            Assert.That(Directory.GetFiles(directory.Path, "*.tmp"), Is.Empty);
            AssertNoSecret(created, Secret(content.TrimEnd()));
            if (!OperatingSystem.IsWindows())
                Assert.That(File.GetUnixFileMode(KeyPath(directory)), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
        });
    }

    [Test, Parallelizable]
    public async Task EnsureKey_GenerateIfMissingWithExistingFile_UsesFileUnchanged() {
        using TemporaryDirectory directory = new();
        string key = NewKey();
        await File.WriteAllTextAsync(KeyPath(directory), key + "\n");

        CliResult result = await Run(directory, [.. Arguments(directory), "--generate-if-missing"]);

        Assert.That(result.ExitCode, Is.Zero, result.StdErr);
        EnsureKeyReceipt receipt = Json.Read<EnsureKeyReceipt>(result.StdOut);
        string content = await File.ReadAllTextAsync(KeyPath(directory));
        Assert.Multiple(() => {
            Assert.That(receipt.Outcome, Is.EqualTo("created"));
            Assert.That(receipt.KeyId, Is.EqualTo(key[..12]));
            Assert.That(content, Is.EqualTo(key + "\n"));
        });
    }

    [Test, Parallelizable]
    public async Task EnsureKey_GenerateIfMissingWithNameTaken_PublishesFileWithoutRows() {
        using TemporaryDirectory directory = new();
        await Create(directory, NewKey());
        File.Delete(KeyPath(directory));

        CliResult result = await Run(directory, [.. Arguments(directory), "--generate-if-missing"]);

        string content = await File.ReadAllTextAsync(KeyPath(directory));
        AssertRefused(result, "name_taken", Secret(content.TrimEnd()));
        Assert.That(await CountRows(directory), Is.EqualTo((1L, 1L)));
    }

    [Test, Parallelizable]
    public async Task EnsureKey_MissingKeyFile_RefusesWithoutRows() {
        using TemporaryDirectory directory = new();

        CliResult result = await Run(directory, Arguments(directory));

        AssertRefused(result, "key_file_missing", "unused-secret");
        Assert.That(File.Exists(KeyPath(directory)), Is.False);
        Assert.That(await CountRows(directory), Is.EqualTo((0L, 0L)));
    }

    [TestCase(ValidKey + "\r\n", TestName = "EnsureKey_KeyFileWithCrLf_RefusesInvalid")]
    [TestCase(ValidKey + "\n\n", TestName = "EnsureKey_KeyFileWithTwoLineFeeds_RefusesInvalid")]
    [TestCase(ValidKey + " ", TestName = "EnsureKey_KeyFileWithTrailingSpace_RefusesInvalid")]
    [TestCase(ValidKey + "\n" + ValidKey, TestName = "EnsureKey_KeyFileWithSecondLine_RefusesInvalid")]
    [TestCase("﻿" + ValidKey, TestName = "EnsureKey_KeyFileWithByteOrderMark_RefusesInvalid")]
    [TestCase("abcdefghijkl.ABCDEFGHIJKLMNOPQRSTUVWX", TestName = "EnsureKey_KeyFileWithLowercaseKeyId_RefusesInvalid")]
    [TestCase("ABCDEFGHIJK.ABCDEFGHIJKLMNOPQRSTUVWX", TestName = "EnsureKey_KeyFileWithShortKeyId_RefusesInvalid")]
    [TestCase("ABCDEFGHIJKL.ABCDEFGHIJKLMNOPQRSTUVW", TestName = "EnsureKey_KeyFileWithShortSecret_RefusesInvalid")]
    [TestCase("ABCDEFGHIJKLABCDEFGHIJKLMNOPQRSTUVWX", TestName = "EnsureKey_KeyFileWithoutDot_RefusesInvalid")]
    [TestCase("", TestName = "EnsureKey_EmptyKeyFile_RefusesInvalid")]
    [Parallelizable]
    public async Task EnsureKey_InvalidKeyFile_RefusesWithoutRows(string content) {
        using TemporaryDirectory directory = new();
        await File.WriteAllTextAsync(KeyPath(directory), content);

        CliResult result = await Run(directory, Arguments(directory));

        AssertRefused(result, "key_file_invalid", "ABCDEFGHIJKLMNOPQRSTUVW");
        Assert.That(await CountRows(directory), Is.EqualTo((0L, 0L)));
    }

    [Test, Parallelizable]
    public async Task EnsureKey_MissingPepperWithAuthDisabled_RefusesWithoutRows() {
        using TemporaryDirectory directory = new();
        string key = NewKey();
        await File.WriteAllTextAsync(KeyPath(directory), key);

        CliResult result = await Run(directory, Arguments(directory), environment => {
            environment.Remove("DIVOID_KEY_PEPPER");
            environment["Auth__Enabled"] = "false";
        });

        AssertRefused(result, "missing_pepper", Secret(key));
        Assert.That(await CountRows(directory), Is.EqualTo((0L, 0L)));
    }

    [TestCase("--name processor --permissions read", TestName = "EnsureKey_WithoutKeyFile_RefusesUsage")]
    [TestCase("--name processor --permissions read --key-file divoid.key --key ABCDEFGHIJKLMNOPQRSTUVWX", TestName = "EnsureKey_UnknownArgument_RefusesUsageWithoutEchoingIt")]
    [Parallelizable]
    public async Task EnsureKey_InvalidArguments_RefusesUsageWithoutDatabase(string arguments) {
        using TemporaryDirectory directory = new();

        CliResult result = await Run(directory, arguments.Split(' '));

        AssertRefused(result, "usage", "ABCDEFGHIJKLMNOPQRSTUVWX");
        Assert.That(File.Exists(DatabasePath(directory)), Is.False);
    }

    [Test, Parallelizable]
    public async Task EnsureKey_UnknownPermission_RefusesUsageWithoutRows() {
        using TemporaryDirectory directory = new();
        string key = NewKey();
        await File.WriteAllTextAsync(KeyPath(directory), key);

        CliResult result = await Run(directory, Arguments(directory, permissions: "read,root"));

        AssertRefused(result, "usage", Secret(key));
        Assert.That(await CountRows(directory), Is.EqualTo((0L, 0L)));
    }

    [Test, Parallelizable]
    public async Task EnsureKey_DuplicateKeyId_RefusesAmbiguousWithoutNewRows() {
        using TemporaryDirectory directory = new();
        string key = NewKey();
        EnsureKeyReceipt created = await Create(directory, key);
        await WithDatabase(directory, database => database.Insert<ApiKey>()
            .Columns(k => k.UserId, k => k.KeyId, k => k.KeyHash, k => k.Permissions, k => k.Enabled, k => k.CreatedAt)
            .Values(created.UserId, created.KeyId, new byte[32], "[\"read\"]", true, DateTime.UtcNow)
            .ExecuteAsync());

        CliResult result = await Run(directory, Arguments(directory));

        AssertRefused(result, "key_ambiguous", Secret(key));
        Assert.That(await CountRows(directory), Is.EqualTo((1L, 2L)));
    }

    [Test, Parallelizable]
    public async Task EnsureKey_SameKeyIdWithOtherSecret_RefusesMismatchWithoutNewRows() {
        using TemporaryDirectory directory = new();
        string key = NewKey();
        await Create(directory, key);
        string other = NewKey(key[..12]);
        await File.WriteAllTextAsync(KeyPath(directory), other);

        CliResult result = await Run(directory, Arguments(directory));

        AssertRefused(result, "key_mismatch", Secret(other));
        Assert.That(await CountRows(directory), Is.EqualTo((1L, 1L)));
    }

    [TestCase("disabled-key", TestName = "EnsureKey_DisabledKey_RefusesUnusable")]
    [TestCase("disabled-user", TestName = "EnsureKey_DisabledUser_RefusesUnusable")]
    [TestCase("expired-key", TestName = "EnsureKey_ExpiredKey_RefusesUnusable")]
    [TestCase("missing-user", TestName = "EnsureKey_KeyOfMissingUser_RefusesUnusable")]
    [Parallelizable]
    public async Task EnsureKey_UnusableKey_RefusesUnusableWithoutNewRows(string state) {
        using TemporaryDirectory directory = new();
        string key = NewKey();
        EnsureKeyReceipt created = await Create(directory, key);
        DateTime? expired = DateTime.UtcNow.AddDays(-1);
        long changed = await WithDatabase(directory, database => state switch {
            "disabled-key" => database.Update<ApiKey>().Set(k => k.Enabled == false).Where(k => k.Id == created.ApiKeyId).ExecuteAsync(),
            "disabled-user" => database.Update<User>().Set(u => u.Enabled == false).Where(u => u.Id == created.UserId).ExecuteAsync(),
            "expired-key" => database.Update<ApiKey>().Set(k => k.ExpiresAt == expired).Where(k => k.Id == created.ApiKeyId).ExecuteAsync(),
            _ => database.Update<ApiKey>().Set(k => k.UserId == created.UserId + 1000).Where(k => k.Id == created.ApiKeyId).ExecuteAsync()
        });

        CliResult result = await Run(directory, Arguments(directory));

        Assert.That(changed, Is.EqualTo(1));
        AssertRefused(result, "key_unusable", Secret(key));
        Assert.That(await CountRows(directory), Is.EqualTo((1L, 1L)));
    }

    [TestCase("other", "read,write", TestName = "EnsureKey_OtherName_RefusesPrincipalMismatch")]
    [TestCase("processor", "admin,read,write", TestName = "EnsureKey_SupersetPermissions_RefusesPrincipalMismatch")]
    [TestCase("processor", "read", TestName = "EnsureKey_SubsetPermissions_RefusesPrincipalMismatch")]
    [Parallelizable]
    public async Task EnsureKey_OtherPrincipal_RefusesPrincipalMismatchWithoutNewRows(string name, string permissions) {
        using TemporaryDirectory directory = new();
        string key = NewKey();
        await Create(directory, key);

        CliResult result = await Run(directory, Arguments(directory, name, permissions));

        AssertRefused(result, "principal_mismatch", Secret(key));
        Assert.That(await CountRows(directory), Is.EqualTo((1L, 1L)));
    }

    [Test, Parallelizable]
    public async Task EnsureKey_NameTakenByOtherKey_RefusesNameTakenWithoutNewRows() {
        using TemporaryDirectory directory = new();
        await Create(directory, NewKey());
        string other = NewKey();
        await File.WriteAllTextAsync(KeyPath(directory), other);

        CliResult result = await Run(directory, Arguments(directory));

        AssertRefused(result, "name_taken", Secret(other));
        Assert.That(await CountRows(directory), Is.EqualTo((1L, 1L)));
    }

    [TestCase(false, TestName = "EnsureKey_GenerateIntoMissingDirectory_FailsRetryably")]
    [TestCase(true, TestName = "EnsureKey_GenerateOntoExistingDirectory_FailsRetryablyWithoutTemporaryFile")]
    [Parallelizable]
    public async Task EnsureKey_KeyFilePublishFails_ExitsOneWithoutRowsOrLeftovers(bool targetIsDirectory) {
        using TemporaryDirectory directory = new();
        string target = Path.Combine(directory.Path, "target", "divoid.key");
        if (targetIsDirectory)
            Directory.CreateDirectory(target);

        CliResult result = await Run(directory, ["--name", "processor", "--permissions", "read,write", "--key-file", target, "--generate-if-missing"]);

        Assert.That(result.StdErr, Does.Contain("error: "));
        Assert.That(result.StdErr, Does.Contain("event=cli.ensure-key exitCode=1"));
        Assert.That(result.ExitCode, Is.EqualTo(1), result.StdErr);
        Assert.That(result.StdOut, Is.Empty);
        Assert.That(Directory.GetFiles(directory.Path, "*.tmp", SearchOption.AllDirectories), Is.Empty);
        Assert.That(await CountRows(directory), Is.EqualTo((0L, 0L)));
    }
}
