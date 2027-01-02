using Backend.Models;
using Backend.Models.Imports;
using Backend.Models.Nodes;
using Backend.tests.Fixtures;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>
/// reads what the import command reports and prints
/// </summary>
[TestFixture, Parallelizable]
public class CliImportReportTests {

    static async Task<ImportInstance> Prepared(ImportBackend backend = ImportBackend.Sqlite) {
        ImportInstance instance = new(backend);
        long user = await instance.AddUser("importer");
        CliResult result = await instance.Run("prepare-import", "--first-new-id", "5000", "--default-owner", user.ToString());
        Assert.That(result.ExitCode, Is.Zero, result.StdErr);
        return instance;
    }

    static async Task<CliResult> Import(ImportInstance instance, ReleasedPackage package, int exitCode = 0, params string[] options) {
        CliResult result = await instance.Run(["import-package", package.Folder, "--release", package.Write(), .. options]);
        Assert.That(result.ExitCode, Is.EqualTo(exitCode), result.StdErr);
        return result;
    }

    static ReleasedPackage Package(string releasedAt, params long[] ids) {
        ReleasedPackage package = new() { ReleasedAt = releasedAt };
        foreach (long id in ids)
            package.Node(id);
        return package;
    }

    static async Task<long[]> Rows(ImportInstance instance) => [
        await instance.Entities.Load<Node>(DB.Count()).ExecuteScalarAsync<long>(),
        await instance.Entities.Load<NodeLink>(DB.Count()).ExecuteScalarAsync<long>(),
        await instance.Entities.Load<NodeType>(DB.Count()).ExecuteScalarAsync<long>(),
        await instance.Entities.Load<ImportedNode>(DB.Count()).ExecuteScalarAsync<long>(),
        await instance.Entities.Load<ImportedLink>(DB.Count()).ExecuteScalarAsync<long>(),
        await instance.Entities.Load<Metadata>(DB.Count()).ExecuteScalarAsync<long>()
    ];

    [TestCase(null, 3, TestName = "ImportPackage_NodeGoneAndNodeWithdrawn_KeepsAndReportsThemApart")]
    [TestCase("2030-05-15T00:00:00", 3, TestName = "ImportPackage_PartialExport_DoesNotJudgeWhatIsMissing")]
    [Parallelizable]
    public async Task ImportPackage_NodesNoLongerReleased_Keeps(string? changedSince, int exitCode) {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage first = Package("2030-05-01T08:00:00", 11, 12, 13);
        first.Link(11, 12);
        await Import(instance, first);
        using ReleasedPackage second = Package("2030-06-01T08:00:00", 11);
        second.LeftOut.Add(13);
        second.ChangedSince = changedSince;

        CliResult result = await Import(instance, second, exitCode);

        Assert.That(PrintedReport.At(result, "withdrawn"), Is.EqualTo(new[] { 13L }));
        Assert.That(PrintedReport.At(result, "missingJudged"), Is.EqualTo(changedSince == null));
        Assert.That(PrintedReport.At(result, "missingInSource", "nodes"), Is.EqualTo(changedSince == null ? new[] { 12L } : Array.Empty<long>()));
        Assert.That(await instance.CountNodes(), Is.EqualTo(3));
    }

    [TestCase(true, 0, TestName = "ImportPackage_PartialExportWithoutTheNodes_ReportsNothingMissing")]
    [TestCase(false, 3, TestName = "ImportPackage_LinkGoneBetweenReleasedNodes_KeepsAndReports")]
    [Parallelizable]
    public async Task ImportPackage_LinkNoLongerListed_Keeps(bool partial, int exitCode) {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage first = Package("2030-05-01T08:00:00", 11, 12);
        first.Link(11, 12);
        await Import(instance, first);
        using ReleasedPackage second = Package("2030-06-01T08:00:00", 11, 12);
        second.ChangedSince = partial ? "2030-05-15T00:00:00" : null;

        CliResult result = await Import(instance, second, exitCode);

        Assert.That((object[])PrintedReport.At(result, "missingInSource", "links")!, Has.Length.EqualTo(partial ? 0 : 1));
        Assert.That(await instance.Entities.Load<NodeLink>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(1));
    }

    [Test, Parallelizable]
    public async Task ImportPackage_Check_WritesNothingAndReportsWhatTheRunDoes() {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage first = Package("2030-05-01T08:00:00", 11, 12, 13, 14);
        first.Link(11, 12);
        await Import(instance, first);
        await instance.Entities.Update<Node>().Set(n => n.Name == "mine").Where(n => n.Id == 11).ExecuteAsync();
        await instance.Entities.Delete<Node>().Where(n => n.Id == 14).ExecuteAsync();
        using ReleasedPackage second = Package("2030-06-01T08:00:00", 11, 12, 14, 15, 16);
        second.Part = "meadow";
        second.Nodes[3]["type"] = "harvest";
        second.Nodes[3]["rootNodeId"] = 999L;
        second.Nodes[3]["access"] = "None";
        second.Link(11, 12);
        second.Link(15, 16, "Bidirectional", "near");
        second.Link(14, 15);
        second.BorderLink(16, 13, 16);
        second.BorderLink(16, 900, 16);
        long[] before = await Rows(instance);
        byte[] file = File.ReadAllBytes(instance.DatabaseFile);

        CliResult checkedOnly = await Import(instance, second, 3, "--check");

        Assert.That(await Rows(instance), Is.EqualTo(before));
        Assert.That(File.ReadAllBytes(instance.DatabaseFile), Is.EqualTo(file));
        CliResult run = await Import(instance, second, 3);
        Assert.That(await Rows(instance), Is.Not.EqualTo(before));
        Assert.That(run.StdOut, Is.EqualTo(checkedOnly.StdOut));
        Assert.That(PrintedReport.At(run, "links", "created"), Is.EqualTo(2));
        Assert.That(PrintedReport.At(run, "newPart", "first"), Is.True);
        Assert.That(PrintedReport.At(run, "newPart", "knownParts"), Is.EqualTo(new[] { "orchard" }));
        Assert.That(PrintedReport.At(run, "withoutVector"), Is.EqualTo(new[] { 11L, 12L, 15L, 16L }));
    }

    [Test, Parallelizable]
    public async Task ImportPackage_CheckOfAnUpdate_LeavesTheFileUnchanged() {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage first = Package("2030-05-01T08:00:00", 11, 12);
        first.Link(11, 12);
        await Import(instance, first);
        using ReleasedPackage second = Package("2030-06-01T08:00:00", 11, 12);
        second.Nodes[1]["status"] = "done";
        second.Link(11, 12, "Bidirectional", "near");
        byte[] file = File.ReadAllBytes(instance.DatabaseFile);

        CliResult result = await Import(instance, second, 0, "--check");

        Assert.That(PrintedReport.At(result, "nodes", "updated"), Is.EqualTo(1));
        Assert.That(PrintedReport.At(result, "links", "updated"), Is.EqualTo(1));
        Assert.That(File.ReadAllBytes(instance.DatabaseFile), Is.EqualTo(file));
    }

    [TestCase(ImportBackend.Sqlite)]
    [TestCase(ImportBackend.Postgres, Explicit = true, Category = "PostgresManual", Reason = "requires POSTGRES_CONNECTION")]
    [Parallelizable]
    public async Task ImportPackage_Update_EmptiesTheVectorOnlyForChangedText(ImportBackend backend) {
        using ImportInstance instance = await Prepared(backend);
        using ReleasedPackage first = new();
        first.Node(11, "text");
        first.Node(12, "text");
        await Import(instance, first);
        string vector = backend == ImportBackend.Postgres ? "array_fill(0.5::real, ARRAY[768])::vector" : "x'0102'";
        await instance.Entities.DBClient.NonQueryAsync($"UPDATE node SET embedding = {vector}");
        using ReleasedPackage second = new() { ReleasedAt = "2030-06-01T08:00:00" };
        second.Node(11, "other text");
        second.Node(12, "text")["status"] = "done";

        CliResult result = await Import(instance, second);

        Assert.That(PrintedReport.At(result, "nodes", "updated"), Is.EqualTo(2));
        Assert.That(PrintedReport.At(result, "withoutVector"), Is.EqualTo(new[] { 11L }));
        Assert.That(await instance.Entities.Load<Node>(n => n.Id).Where(n => n.Embedding == null).ExecuteScalarAsync<long>(), Is.EqualTo(11));
        Assert.That(await instance.Entities.Load<Node>(DB.Count()).Where(n => n.Embedding == null).ExecuteScalarAsync<long>(), Is.EqualTo(1));
    }

    [TestCase("node", "node 11", TestName = "ImportPackage_DatabaseErrorOnNode_PrintsNoValues")]
    [TestCase("nodelink", "link 11-12", TestName = "ImportPackage_DatabaseErrorOnLink_PrintsNoValues")]
    [Parallelizable]
    public async Task ImportPackage_DatabaseError_PrintsNoValues(string table, string subject) {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage package = new();
        package.Node(11, "secret text")["name"] = "secret name";
        package.Node(12);
        package.Link(11, 12, "None", "secret label");
        await instance.Entities.DBClient.NonQueryAsync($"CREATE TRIGGER refuse BEFORE INSERT ON {table} BEGIN SELECT RAISE(ABORT, 'secret value'); END");

        CliResult result = await Import(instance, package, 1);

        Assert.That(result.StdErr, Does.Contain($"error: StatementException {subject} database=1811"));
        Assert.That(result.StdErr + result.StdOut, Does.Not.Contain("secret"));
    }

    [Test, Parallelizable]
    public async Task ImportPackage_DatabaseUnreachable_PrintsNoAddress() {
        using ReleasedPackage package = Package("2030-05-01T08:00:00", 11);
        string release = package.Write();

        CliResult result = await CliProcess.RunAsync(["import-package", package.Folder, "--release", release], environment => {
            environment["Database__Type"] = "Postgres";
            environment["Database__Host"] = "127.0.0.1";
            environment["Database__Port"] = "1";
            environment["Database__Instance"] = "hidden_instance";
            environment["Database__User"] = "hidden_user";
            environment["Database__Password"] = "hidden_password";
        });

        Assert.That(result.ExitCode, Is.EqualTo(1), result.StdErr);
        Assert.That(result.StdErr, Does.Contain("error: "));
        Assert.That(result.StdErr + result.StdOut, Does.Not.Contain("127.0.0.1").And.Not.Contain("hidden_"));
    }

    [Test, Parallelizable]
    public async Task ImportPackage_LinkBroughtByANewerRelease_IsNotMissingInAnOlderOne() {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage older = Package("2030-05-01T08:00:00", 11, 12);
        await Import(instance, older);
        using ReleasedPackage newer = Package("2030-06-01T08:00:00", 11, 12);
        newer.Part = "meadow";
        newer.Link(11, 12);
        await Import(instance, newer);

        CliResult result = await Import(instance, older);

        Assert.That((object[])PrintedReport.At(result, "missingInSource", "links")!, Is.Empty);
    }
}
