using Backend.Models.Auth;
using Backend.Models.Users;
using Backend.tests.Fixtures;
using Microsoft.Data.Sqlite;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Info;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>Runs the built backend executable with the enroll verb and checks exit code, output and database.</summary>
[TestFixture, Parallelizable]
public class CliEnrollTests {
    static string DatabasePath(TemporaryDirectory directory) => Path.Combine(directory.Path, "divoid.db3");

    static Task<CliResult> Run(TemporaryDirectory directory, string arguments, Action<IDictionary<string, string?>>? configure = null) =>
        Run(directory, arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries), configure);

    static Task<CliResult> Run(TemporaryDirectory directory, string[] arguments, Action<IDictionary<string, string?>>? configure = null) =>
        CliProcess.RunAsync(["enroll", .. arguments], environment => {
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

    static async Task<EnrollmentDetails> Enrolled(TemporaryDirectory directory, string arguments) {
        CliResult result = await Run(directory, arguments);
        Assert.That(result.ExitCode, Is.Zero, result.StdErr);
        Assert.That(result.StdOut.TrimEnd().Split('\n'), Has.Length.EqualTo(1));
        EnrollmentDetails details = Json.Read<EnrollmentDetails>(result.StdOut);
        Assert.That(result.StdErr, Does.Contain("event=enrollment.created"));
        Assert.That(result.StdErr, Does.Not.Contain(details.Token[13..]));
        return details;
    }

    static void AssertRefused(CliResult result, string reason) {
        Assert.That(result.StdErr, Does.Contain($"error: {reason}"));
        Assert.That(result.ExitCode, Is.EqualTo(2), result.StdErr);
        Assert.That(result.StdOut, Is.Empty);
    }

    static async Task<long> CountKeys(TemporaryDirectory directory) {
        await using SqliteConnection connection = Open(directory);
        return await Entities(connection).Load<ApiKey>(DB.Count()).ExecuteScalarAsync<long>();
    }

    static async Task<UserDetails> RedeemAndLogin(TemporaryDirectory directory, string token) {
        string key = EnrollmentFixture.NewKey();
        await using SqliteConnection connection = Open(directory);
        using JwtAuthFixture server = new(Entities(connection));
        await server.HttpService().Post<RedemptionParameters, RedemptionDetails>(Rest.Path(TestSetup.BaseUrl, "api", "apikeys", "enrollments", "redemptions"),
            new RedemptionParameters { Token = token, Key = key });
        return await server.HttpService().Get<UserDetails>(Rest.Path(TestSetup.BaseUrl, "api", "users", "me"), new HttpOptions { TokenProvider = new NodeChangeTokenProvider(key) });
    }

    [Test, Parallelizable]
    public async Task Enroll_NewName_PrintsATokenTheServerRedeems() {
        using TemporaryDirectory directory = new();

        EnrollmentDetails enrollment = await Enrolled(directory, "--name Nova");

        UserDetails me = await RedeemAndLogin(directory, enrollment.Token);
        Assert.That(me.Id, Is.EqualTo(enrollment.UserId));
        Assert.That(me.Name, Is.EqualTo("Nova"));
        Assert.That(me.Permissions, Is.EquivalentTo(new[] { "read", "write" }));
    }

    [Test, Parallelizable]
    public async Task Enroll_ExistingUserWithPermissions_RedeemsForThatUser() {
        using TemporaryDirectory directory = new();
        EnrollmentDetails first = await Enrolled(directory, "--name Nova");

        EnrollmentDetails second = await Enrolled(directory, $"--user-id {first.UserId} --permissions read");

        UserDetails me = await RedeemAndLogin(directory, second.Token);
        Assert.That(me.Id, Is.EqualTo(first.UserId));
        Assert.That(me.Permissions, Is.EquivalentTo(new[] { "read" }));
    }

    [Test, Parallelizable]
    public async Task Enroll_PermissionsWithSpaces_AreTrimmed() {
        using TemporaryDirectory directory = new();

        CliResult result = await Run(directory, ["--name", "Nova", "--permissions", " read , write "]);

        Assert.That(result.ExitCode, Is.Zero, result.StdErr);
        Assert.That(Json.Read<EnrollmentDetails>(result.StdOut).Permissions, Is.EqualTo(new[] { "read", "write" }));
    }

    [TestCase("--name Nova", "A user with this name already exists", TestName = "Enroll_NameExists_IsRefused")]
    [TestCase("--name Vega --permissions read,admin", "An enrollment never grants admin permission", TestName = "Enroll_AdminPermission_IsRefused")]
    [TestCase("--user-id 4711", "", TestName = "Enroll_UnknownUser_IsRefused")]
    [TestCase("", "An enrollment needs either", TestName = "Enroll_WithoutTarget_IsRefused")]
    [Parallelizable]
    public async Task Enroll_UnusableRequest_IsRefusedWithoutNewRow(string arguments, string reason) {
        using TemporaryDirectory directory = new();
        await Enrolled(directory, "--name Nova");

        AssertRefused(await Run(directory, arguments), reason);

        Assert.That(await CountKeys(directory), Is.EqualTo(1));
    }

    [TestCase("--name", TestName = "Enroll_NameWithoutValue_RefusesUsage")]
    [TestCase("--user-id Nova", TestName = "Enroll_UserIdNotANumber_RefusesUsage")]
    [TestCase("--name Nova --token ABCDEFGHIJKL", TestName = "Enroll_UnknownArgument_RefusesUsage")]
    [Parallelizable]
    public async Task Enroll_InvalidArguments_RefusesUsageWithoutDatabase(string arguments) {
        using TemporaryDirectory directory = new();

        AssertRefused(await Run(directory, arguments), "usage: ");

        Assert.That(File.Exists(DatabasePath(directory)), Is.False);
    }

    [Test, Parallelizable]
    public async Task Enroll_MissingPepperWithAuthDisabled_IsRefusedWithoutRow() {
        using TemporaryDirectory directory = new();

        CliResult result = await Run(directory, "--name Nova", environment => {
            environment.Remove("DIVOID_KEY_PEPPER");
            environment["Auth__Enabled"] = "false";
        });

        AssertRefused(result, "missing_pepper: ");
        Assert.That(await CountKeys(directory), Is.Zero);
    }
}
