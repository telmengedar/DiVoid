using System.Security.Cryptography;
using Backend.Models;
using Backend.Models.Imports;
using Backend.Models.Nodes;
using Backend.Services.ChangeStreams;
using Backend.Services.Imports;
using Backend.Services.Transactions;
using Backend.tests.Fixtures;
using Pooshit.Json;
using Pooshit.Ocelot.Schemas;

namespace Backend.tests.Tests;

/// <summary>
/// runs the built backend executable with the prepare-import verb
/// </summary>
[TestFixture, Parallelizable]
public class CliPrepareImportTests {

    static Task<CliResult> Prepare(ImportInstance instance, long firstNewId, long defaultOwner, params string[] owners) =>
        instance.Run(["prepare-import", "--first-new-id", firstNewId.ToString(), "--default-owner", defaultOwner.ToString(), .. owners.SelectMany(o => new[] { "--owner", o })]);

    static string Checksum(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));

    [Test, Parallelizable]
    public async Task PrepareImport_DatabaseWithNodeInOldSchema_RefusesAndLeavesFileUnchanged() {
        using ImportInstance instance = new();
        SchemaService schema = new(instance.Entities.DBClient);
        await schema.CreateOrUpdateSchema<Node>(null);
        await instance.Entities.Insert<Node>().Columns(n => n.TypeId, n => n.Name).Values(1L, "kept").ExecuteAsync();
        string before = Checksum(instance.DatabaseFile);

        CliResult result = await Prepare(instance, 5000, 1);

        Assert.Multiple(async () => {
            Assert.That(result.ExitCode, Is.EqualTo(2), result.StdErr);
            Assert.That(result.StdErr, Does.Contain("error: not_empty:"));
            Assert.That(Checksum(instance.DatabaseFile), Is.EqualTo(before));
            Assert.That(await schema.ExistsSchema<Metadata>(null), Is.False);
        });
    }

    [Test, Parallelizable]
    public async Task PrepareImport_DatabaseWithLinkOnly_Refuses() {
        using ImportInstance instance = new();
        long user = await instance.AddUser("importer");
        await instance.Entities.Insert<NodeLink>().Columns(l => l.SourceId, l => l.TargetId).Values(3L, 4L).ExecuteAsync();

        CliResult result = await Prepare(instance, 5000, user);

        Assert.Multiple(async () => {
            Assert.That(result.ExitCode, Is.EqualTo(2), result.StdErr);
            Assert.That(await instance.Fact(MetadataKeys.ImportTarget), Is.Null);
        });
    }

    [Test, Parallelizable]
    public async Task Prepare_NodeWrittenAfterTheFirstCheck_Refuses() {
        using ImportInstance instance = new();
        long user = await instance.AddUser("importer");
        ImportTargetService target = new(instance.Entities, new UnitOfWorkRunner(instance.Entities, new ChangeHub(), []));
        await target.RequireEmpty();
        await instance.CreateNode("between");

        Assert.That(() => target.Prepare(new() { FirstNewId = 5000, DefaultOwner = user, Owners = [] }),
            Throws.ArgumentException.With.Message.StartsWith("not_empty:"));
        Assert.That(await instance.Fact(MetadataKeys.ImportTarget), Is.Null);
    }

    [TestCase(ImportBackend.Sqlite)]
    [TestCase(ImportBackend.Postgres, Explicit = true, Category = "PostgresManual", Reason = "requires POSTGRES_CONNECTION")]
    [Parallelizable]
    public async Task PrepareImport_EmptyDatabase_NextNodeGetsTheFirstNewId(ImportBackend backend) {
        using ImportInstance instance = new(backend);
        long user = await instance.AddUser("importer");

        CliResult result = await Prepare(instance, 5000, user);

        Assert.That(result.ExitCode, Is.Zero, result.StdErr);
        Assert.That(await instance.CreateNode("first"), Is.EqualTo(5000));
    }

    [Test, Parallelizable]
    public async Task PrepareImport_RunAgainBeforeNodesExist_ReplacesTheMark() {
        using ImportInstance instance = new();
        long first = await instance.AddUser("first");
        long second = await instance.AddUser("second");
        await Prepare(instance, 900, first, $"7:{first}");

        CliResult result = await Prepare(instance, 5000, second, $"7:{second}", $"0:{first}");

        Assert.That(result.ExitCode, Is.Zero, result.StdErr);
        ImportTargetMark mark = Json.Read<ImportTargetMark>(await instance.Fact(MetadataKeys.ImportTarget));
        Assert.Multiple(async () => {
            Assert.That(mark.FirstNewId, Is.EqualTo(5000));
            Assert.That(mark.DefaultOwner, Is.EqualTo(second));
            Assert.That(mark.Owners.Select(o => (o.OldId, o.NewId)), Is.EqualTo(new[] { (7L, second), (0L, first) }));
            Assert.That(await instance.CreateNode("first"), Is.EqualTo(5000));
        });
    }

    [TestCase(5000, 99, "", "unknown_user", TestName = "PrepareImport_UnknownDefaultOwner_Refuses")]
    [TestCase(5000, 1, "7:99", "unknown_user", TestName = "PrepareImport_UnknownMappedUser_Refuses")]
    [TestCase(5000, 1, "7:1,7:1", "owner_twice", TestName = "PrepareImport_OldOwnerTwice_Refuses")]
    [TestCase(1, 1, "", "first_new_id", TestName = "PrepareImport_FirstNewIdOne_Refuses")]
    [TestCase(5000, 1, "7", "usage", TestName = "PrepareImport_OwnerWithoutColon_Refuses")]
    [Parallelizable]
    public async Task PrepareImport_InvalidCall_Refuses(long firstNewId, long defaultOwner, string owners, string code) {
        using ImportInstance instance = new();
        Assert.That(await instance.AddUser("importer"), Is.EqualTo(1));

        CliResult result = await Prepare(instance, firstNewId, defaultOwner, owners.Split(',', StringSplitOptions.RemoveEmptyEntries));

        Assert.Multiple(async () => {
            Assert.That(result.ExitCode, Is.EqualTo(2), result.StdErr);
            Assert.That(result.StdErr, Does.Contain($"error: {code}:"));
            Assert.That(await instance.Fact(MetadataKeys.ImportTarget), Is.Null);
        });
    }
}
