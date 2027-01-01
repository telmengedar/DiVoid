using System.Net;
using Backend.Models.ScriptRequests;
using Backend.Services.ScriptRequests;
using Backend.tests.Fixtures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>A query from its access over its request to its Yes, without a database behind it.</summary>
[TestFixture, Parallelizable]
public sealed class ScriptQueryRequestTests {
    const string Password = "database-password-value";

    static Dictionary<string, string?> Nowhere(string? rights = "read") =>
        QueryDatabase.Settings("127.0.0.1", 1, "other", "reader", Password, rights);

    static (ScriptAccess? Found, LogCapture Logs) Offered(Dictionary<string, string?> settings) {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        LogCapture logs = new();
        ILogger<ScriptAccessList> logger = LoggerFactory.Create(builder => builder.AddProvider(logs)).CreateLogger<ScriptAccessList>();
        ScriptAccessList accesses = new(configuration.GetSection("Scripts").Get<ScriptRequestOptions>()!, configuration,
            new ScriptCatalog(TestRunDirectory.DatabasePath("none")), logger);
        return (accesses.Find("db"), logs);
    }

    static bool Refused(LogCapture logs, string reason) =>
        logs.Entries.Any(entry => entry.Fields.TryGetValue("Reason", out object? logged) && Equals(logged, reason));

    static Dictionary<string, string?> Own(string type, string host, string port, string database) {
        Dictionary<string, string?> settings = QueryDatabase.Settings(host, int.Parse(port), database, "reader", Password);
        settings["Database:Type"] = type;
        settings["Database:Host"] = "db.internal";
        settings["Database:Port"] = "5432";
        settings["Database:Instance"] = "divoid";
        return settings;
    }

    [TestCase("PostgreSQL", "db.internal", "5432", "divoid"), Parallelizable, Category("Unit")]
    [TestCase("PostgreSQL", "DB.Internal", "5432", "DiVoid")]
    [TestCase("", "db.internal", "5432", "divoid")]
    [TestCase("PostgreSQL", "db.internal.", "5432", "divoid")]
    public void Find_OwnDatabaseIsRefusedAsAccess_AndSaysWhy(string type, string host, string port, string database) {
        (ScriptAccess? found, LogCapture logs) = Offered(Own(type, host, port, database));

        Assert.That(found, Is.Null);
        Assert.That(Refused(logs, "own_database"), Is.True);
    }

    [TestCase("PostgreSQL", "db.internal", "5432", "mamgo"), Parallelizable, Category("Unit")]
    [TestCase("PostgreSQL", "db.internal", "5433", "divoid")]
    [TestCase("PostgreSQL", "other.internal", "5432", "divoid")]
    [TestCase("Sqlite", "db.internal", "5432", "divoid")]
    public void Find_AnotherDatabaseThanDiVoidsOwn_IsOffered(string type, string host, string port, string database) {
        (ScriptAccess? found, _) = Offered(Own(type, host, port, database));

        Assert.That(found, Is.Not.Null);
    }

    [TestCase(null, "db.internal"), Parallelizable, Category("Unit")]
    [TestCase("5432", "db.internal.")]
    public void Find_OwnDatabaseWrittenDifferentlyInDiVoidsConfiguration_IsRefused(string? port, string host) {
        Dictionary<string, string?> settings = Own("PostgreSQL", "db.internal", "5432", "divoid");
        settings["Database:Host"] = host;
        if (port == null)
            settings.Remove("Database:Port");

        (ScriptAccess? found, LogCapture logs) = Offered(settings);

        Assert.That(found, Is.Null);
        Assert.That(Refused(logs, "own_database"), Is.True);
    }

    [TestCase("db.internal:5432"), Parallelizable, Category("Unit")]
    [TestCase(",db.internal")]
    [TestCase("other.internal,db.internal")]
    [TestCase(" db.internal")]
    [TestCase("tcp://db.internal:5432")]
    public void Find_HostWhichIsNoHostName_IsNotOffered(string host) {
        (ScriptAccess? found, LogCapture logs) = Offered(Own("PostgreSQL", host, "5432", "mamgo"));

        Assert.That(found, Is.Null);
        Assert.That(Refused(logs, "host_is_no_host_name"), Is.True);
    }

    [TestCase(null, "rights_missing"), Parallelizable, Category("Unit")]
    [TestCase("", "rights_missing")]
    [TestCase("Read", "rights_missing")]
    [TestCase("write", "rights_missing")]
    [TestCase("change", "changing_is_not_built")]
    public void Find_AccessWithoutMarkIsNotOffered_AndSaysWhy(string? rights, string reason) {
        (ScriptAccess? found, LogCapture logs) = Offered(Nowhere(rights));

        Assert.That(found, Is.Null);
        Assert.That(Refused(logs, reason), Is.True);
    }

    [TestCase("Description"), Parallelizable, Category("Unit")]
    [TestCase("Host")]
    [TestCase("Port")]
    [TestCase("Database")]
    [TestCase("User")]
    [TestCase("Password")]
    public void Find_DatabaseAccessWithAPartMissing_IsNotOffered(string key) {
        Dictionary<string, string?> settings = Nowhere();
        Assert.That(settings.Remove($"Scripts:Access:db:{key}"), Is.True);

        (ScriptAccess? found, LogCapture logs) = Offered(settings);

        Assert.That(found, Is.Null);
        Assert.That(Refused(logs, "target_incomplete"), Is.True);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_Query_FreezesQueryTargetAndLimitsWithoutThePassword() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: Nowhere());

        ScriptRequestDetails request = await ScriptQueryRequests.WaitingAsync(fixture, "SELECT id\nFROM item");

        ScriptDeclaration declaration = Json.Read<ScriptDeclaration>(request.Declaration);
        Assert.That(request.Script, Is.EqualTo("db"));
        Assert.That(request.Text, Is.EqualTo("SELECT id\nFROM item"));
        Assert.That(declaration.Kind, Is.EqualTo("postgres"));
        Assert.That(declaration.Target.Description, Is.EqualTo("test database"));
        Assert.That(declaration.Target.Host, Is.EqualTo("127.0.0.1"));
        Assert.That(declaration.Target.Port, Is.EqualTo(1));
        Assert.That(declaration.Target.Database, Is.EqualTo("other"));
        Assert.That(declaration.Target.User, Is.EqualTo("reader"));
        Assert.That(declaration.Target.Rights, Is.EqualTo("read"));
        Assert.That(declaration.TimeLimitSeconds, Is.EqualTo(60));
        Assert.That(declaration.MaximumRows, Is.EqualTo(200));
        Assert.That(declaration.MaximumBytes, Is.EqualTo(32768));
        Assert.That(request.Checksum, Does.Match("^[0-9a-f]{64}$"));
        Assert.That(request.Shipped, Is.False);
        ScriptRequest row = await fixture.RowAsync(request.Id);
        Assert.That(row.Text + row.Declaration + row.Parameters, Does.Not.Contain(Password));
    }

    [TestCase("UPDATE item SET name = 'x'", "begins with SELECT or WITH"), Parallelizable, Category("Unit")]
    [TestCase("SELECTED 1", "begins with SELECT or WITH")]
    [TestCase("(SELECT 1)", "begins with SELECT or WITH")]
    [TestCase("", "begins with SELECT or WITH")]
    [TestCase("SELECT 1 -- all", "comment")]
    [TestCase("SELECT '/* no */'", "comment")]
    [TestCase("SELECT '\u0430'", "The query may only hold")]
    [TestCase("SELECT '\u2013'", "The query may only hold")]
    [TestCase("SELECT 1\r\n", "The query may only hold")]
    public async Task CreateAsync_QueryNotReadable_IsRefusedNamingTheRule(string query, string rule) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: Nowhere());

        (HttpStatusCode status, string body) = await ScriptQueryRequests.CreateAsync(fixture, ScriptQueryRequests.Body(query));

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
        Assert.That(body, Does.Contain(rule));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_QueryAtTheLengthAndLineLimits_IsTakenAndOneMoreIsNot() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: Nowhere());
        string longest = "  with a AS (SELECT 1) SELECT '".PadRight(1999, 'a') + "'";
        string tallest = "SELECT 1" + new string('\n', 59);

        (HttpStatusCode longTaken, string longBody) = await ScriptQueryRequests.CreateAsync(fixture, ScriptQueryRequests.Body(longest));
        (HttpStatusCode tallTaken, string tallBody) = await ScriptQueryRequests.CreateAsync(fixture, ScriptQueryRequests.Body(tallest));
        (_, string tooLong) = await ScriptQueryRequests.CreateAsync(fixture, ScriptQueryRequests.Body(longest + " "));
        (_, string tooTall) = await ScriptQueryRequests.CreateAsync(fixture, ScriptQueryRequests.Body(tallest + "\n"));

        Assert.That(longest, Has.Length.EqualTo(2000));
        Assert.That(longTaken, Is.EqualTo(HttpStatusCode.OK), longBody);
        Assert.That(tallTaken, Is.EqualTo(HttpStatusCode.OK), tallBody);
        Assert.That(tooLong, Does.Contain("2000 characters"));
        Assert.That(tooTall, Does.Contain("60 lines"));
    }

    [TestCase("{\"access\":\"db\",\"reason\":\"r\",\"steps\":[{\"method\":\"POST\",\"path\":\"/v1/items\"}]}", "takes a query, no steps"),
     Parallelizable, Category("Unit")]
    [TestCase("{\"access\":\"db\",\"reason\":\"r\",\"query\":\"SELECT 1\",\"steps\":[]}", "takes a query, no steps")]
    [TestCase("{\"script\":\"promote\",\"query\":\"SELECT 1\",\"reason\":\"r\"}", "not both")]
    [TestCase("{\"query\":\"SELECT 1\",\"reason\":\"r\"}", "Unknown access")]
    public async Task CreateAsync_QueryMixedWithAnotherKind_IsRefused(string body, string rule) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: Nowhere());

        (HttpStatusCode status, string answer) = await ScriptQueryRequests.CreateAsync(fixture, body);

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), answer);
        Assert.That(answer, Does.Contain(rule));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_QueryForAnApiAccess_IsRefused() {
        using ApiStandIn api = new();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);

        (HttpStatusCode status, string body) = await ScriptQueryRequests.CreateAsync(fixture, ScriptQueryRequests.Body("SELECT 1", "api"));

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
        Assert.That(body, Does.Contain("takes steps, no query"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_ChangingAccess_TakesNoRequest() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: Nowhere("change"));

        (HttpStatusCode status, string body) = await ScriptQueryRequests.CreateAsync(fixture,
            ScriptQueryRequests.Body("WITH a AS (DELETE FROM item RETURNING id) SELECT * FROM a"));

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
        Assert.That(body, Does.Contain("Unknown access"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_QueryRequestNeedsTheChecksum_AndStartsNothingWithout() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: Nowhere());
        ScriptRequestDetails request = await ScriptQueryRequests.WaitingAsync(fixture, "SELECT 1");
        ScriptRequestDetails other = await ScriptQueryRequests.WaitingAsync(fixture, "SELECT 2");

        foreach (string? checksum in new[] { null, "", other.Checksum }) {
            (HttpStatusCode status, string body) = await ScriptQueryRequests.YesAsync(fixture, request.Id, checksum);

            Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body);
            Assert.That(body, Does.Contain("script_request_checksum"));
        }

        Assert.That((await fixture.RowAsync(request.Id)).State, Is.EqualTo(ScriptRequestState.Waiting));
        Assert.That(fixture.Logs.Messages.Where(message => message.Contains("event=script-request.run.started")), Is.Empty);
    }

    [TestCase("rights"), Parallelizable, Category("Unit")]
    [TestCase("host")]
    [TestCase("database")]
    [TestCase("kind")]
    public async Task ApproveAsync_AccessChangedAfterTheRequest_StartsNothing(string part) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: Nowhere());
        ScriptRequestDetails request = await ScriptQueryRequests.WaitingAsync(fixture, "SELECT 1");
        ScriptAccess access = fixture.Services.GetRequiredService<ScriptRequestOptions>().Access["db"];
        string checksum = request.Checksum;
        switch (part) {
            case "rights":
                access.Rights = "change";
                break;
            case "host":
                access.Host = "elsewhere";
                break;
            case "database":
                access.Database = "elsewhere";
                break;
            default:
                string declaration = request.Declaration.Replace("\"postgres\"", "\"http\"");
                Assert.That(declaration, Is.Not.EqualTo(request.Declaration));
                await fixture.Database.Update<ScriptRequest>().Set(r => r.Declaration == declaration).Where(r => r.Id == request.Id)
                    .ExecuteAsync();
                checksum = (await fixture.ReadAsync(request.Id)).Checksum;
                break;
        }

        (HttpStatusCode status, string body) = await ScriptQueryRequests.YesAsync(fixture, request.Id, checksum);

        Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body);
        Assert.That(body, Does.Contain("script_request_target_changed"));
        Assert.That((await fixture.RowAsync(request.Id)).State, Is.EqualTo(ScriptRequestState.Waiting));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_DatabaseNotReached_FailsAndSaysNothingWasRead() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: Nowhere());
        ScriptRequestDetails request = await ScriptQueryRequests.WaitingAsync(fixture, "SELECT 1");

        await ScriptQueryRequests.YesAsync(fixture, request.Id, request.Checksum);
        ScriptRequest row = await ScriptQueryRequests.EndedAsync(fixture, request.Id);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed));
        Assert.That(row.Output, Is.EqualTo("DiVoid got no result from the database"));
        Assert.That((await fixture.MessagesAsync()).Single().Body, Is.EqualTo(
            $"Script request {request.Id} was released.\nState: failed\nPage: /script-requests/{request.Id}"));
        Assert.That(fixture.Logs.Messages.Where(message => message.Contains("event=script-request.query.connection.broken")), Is.Not.Empty);
        (LogLevel Level, Exception? Exception, IReadOnlyDictionary<string, object?> Fields) failure = fixture.Logs.Entries
            .Single(entry => entry.Fields.ContainsKey("Error"));
        Assert.That(failure.Exception, Is.Null);
        Assert.That(failure.Fields["Error"], Is.EqualTo("NpgsqlException"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ExpireAsync_LostRunOfAQuery_IsUnknownAndTellsNoOutput() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(expiryWorker: false, settings: Nowhere());
        ScriptRequestDetails request = await ScriptQueryRequests.WaitingAsync(fixture, "SELECT 1");
        DateTime since = fixture.Clock.GetUtcNow().UtcDateTime - TimeSpan.FromMinutes(3);
        long releaser = fixture.ReleaserId;
        await fixture.Database.Update<ScriptRequest>()
            .Set(r => r.State == ScriptRequestState.Running, r => r.DecidedBy == releaser, r => r.DecidedAt == since,
                r => r.Output == "left over")
            .Where(r => r.Id == request.Id).ExecuteAsync();

        await fixture.Services.GetRequiredService<IScriptRequestService>().ExpireAsync(default);

        Assert.That((await fixture.RowAsync(request.Id)).State, Is.EqualTo(ScriptRequestState.Unknown));
        Assert.That((await fixture.MessagesAsync()).Single().Body, Is.EqualTo(
            $"Script request {request.Id} was released.\nState: unknown\nLook at the target before asking again.\n" +
            $"Page: /script-requests/{request.Id}"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RefuseAsync_Query_TellsStateAndPage() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: Nowhere());
        ScriptRequestDetails request = await ScriptQueryRequests.WaitingAsync(fixture, "SELECT 1");

        await fixture.RefuseAsync(request.Id, fixture.Token(fixture.ReleaserId));

        Assert.That((await fixture.MessagesAsync()).Single().Body, Is.EqualTo(
            $"Script request {request.Id} was not run.\nState: refused\nPage: /script-requests/{request.Id}"));
    }
}
