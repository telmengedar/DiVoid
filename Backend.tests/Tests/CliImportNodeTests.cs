using System.Text;
using Backend.Models.Imports;
using Backend.Models.Nodes;
using Backend.Services.Imports;
using Backend.tests.Fixtures;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>
/// imports the nodes of released packages
/// </summary>
[TestFixture, Parallelizable]
public class CliImportNodeTests {

    static async Task<ImportInstance> Prepared(ImportBackend backend = ImportBackend.Sqlite, params string[] owners) {
        ImportInstance instance = new(backend);
        long user = await instance.AddUser("importer");
        await instance.AddUser("second");
        CliResult result = await instance.Run(["prepare-import", "--first-new-id", "5000", "--default-owner", user.ToString(), .. owners.SelectMany(o => new[] { "--owner", o })]);
        Assert.That(result.ExitCode, Is.Zero, result.StdErr);
        return instance;
    }

    static async Task<CliResult> Import(ImportInstance instance, ReleasedPackage package, int exitCode = 0) {
        CliResult result = await instance.Run("import-package", package.Folder, "--release", package.Write());
        Assert.That(result.ExitCode, Is.EqualTo(exitCode), result.StdErr);
        return result;
    }

    static async Task<CliResult> Refused(ImportInstance instance, ReleasedPackage package, string reason) {
        CliResult result = await Import(instance, package, 2);
        Assert.That(result.StdErr, Does.Contain(reason));
        return result;
    }

    static Task<Node> Stored(ImportInstance instance, long id) =>
        instance.Entities.Load<Node>(n => n.Id, n => n.TypeId, n => n.Name, n => n.ContentType, n => n.Content, n => n.Substance, n => n.SkipEmbedding,
                    n => n.Status, n => n.Severity, n => n.Refinement, n => n.X, n => n.Y, n => n.OwnerId, n => n.Access, n => n.RootNodeId,
                    n => n.Created, n => n.LastUpdate, n => n.OrganizationId)
                .Where(n => n.Id == id)
                .ExecuteEntityAsync();

    static Task Rename(ImportInstance instance, long id, string name) =>
        instance.Entities.Update<Node>().Set(n => n.Name == name).Where(n => n.Id == id).ExecuteAsync();

    static Task Delete(ImportInstance instance, long id) => instance.Entities.Delete<Node>().Where(n => n.Id == id).ExecuteAsync();

    static ReleasedPackage Package(params (long Id, string Name)[] nodes) {
        ReleasedPackage package = new();
        foreach ((long id, string name) in nodes)
            package.Node(id)["name"] = name;
        return package;
    }

    static ReleasedPackage Later(params (long Id, string Name)[] nodes) {
        ReleasedPackage package = Package(nodes);
        package.ReleasedAt = "2030-06-01T08:00:00";
        return package;
    }

    [TestCase(ImportBackend.Sqlite)]
    [TestCase(ImportBackend.Postgres, Explicit = true, Category = "PostgresManual", Reason = "requires POSTGRES_CONNECTION")]
    [Parallelizable]
    public async Task ImportPackage_EveryKindOfValue_ComesBackEqual(ImportBackend backend) {
        using ImportInstance instance = await Prepared(backend, "7:2");
        using ReleasedPackage package = new();
        const string strange = "Äpfel \U0001F352 line\u2028separator\r\ncrlf\u0001\ttab \"quoted\" \\ back";
        byte[][] contents = [Encoding.UTF8.GetBytes(strange), [0xff, 0xfe, 0x00, 0xc3], [0x50, 0x4b, 0x03, 0x04, 0x00], []];
        for (int i = 0; i < contents.Length; i++) {
            package.Node(21 + i, "x");
            package.Contents[21 + i] = contents[i];
        }

        Dictionary<string, object?> full = package.Node(30);
        full["type"] = null;
        full["name"] = strange;
        full["status"] = "open";
        full["severity"] = -3L;
        full["refinement"] = "ready";
        full["substance"] = "";
        full["x"] = 0.12345678901234568;
        full["y"] = -98765.432109876549;
        full["access"] = "None";
        full["skipEmbedding"] = true;
        full["ownerId"] = 0L;
        full["organizationId"] = 4L;
        full["rootNodeId"] = 21L;
        full["contentType"] = "application/zip";
        full["created"] = "2028-12-31T23:59:59.999999";
        full["lastUpdate"] = "2029-01-01T00:00:00";
        Dictionary<string, object?> empty = package.Node(31);
        empty["name"] = "";

        CliResult result = await Import(instance, package);

        Node node = await Stored(instance, 30);
        Assert.Multiple(async () => {
            for (int i = 0; i < contents.Length; i++)
                Assert.That((await Stored(instance, 21 + i)).Content, Is.Not.Null.And.EqualTo(contents[i]), $"content {i}");
            Assert.That((await Stored(instance, 31)).Content, Is.Null);
            Assert.That((await Stored(instance, 31)).Name, Is.Not.Null.And.Empty);
            Assert.That((await Stored(instance, 31)).Status, Is.Null);
            Assert.That((await Stored(instance, 31)).OwnerId, Is.EqualTo(2));
            Assert.That(await instance.Entities.Load<NodeType>(t => t.Type).Where(t => t.Id == node.TypeId).ExecuteScalarAsync<string>(), Is.Null);
            Assert.That(node.Name, Is.EqualTo(strange));
            Assert.That((node.Status, node.Severity, node.Refinement, node.Substance), Is.EqualTo(("open", (int?)-3, "ready", "")));
            Assert.That((node.X, node.Y), Is.EqualTo((0.12345678901234568, -98765.432109876549)));
            Assert.That((node.Access, node.SkipEmbedding, node.OwnerId), Is.EqualTo((NodeAccess.None, true, 1L)));
            Assert.That((node.RootNodeId, node.OrganizationId, node.ContentType), Is.EqualTo(((long?)21, (long?)null, "application/zip")));
            Assert.That(node.Created.Ticks, Is.EqualTo(new DateTime(2028, 12, 31, 23, 59, 59).AddTicks(9999990).Ticks));
            Assert.That(node.LastUpdate.Ticks, Is.EqualTo(new DateTime(2029, 1, 1).Ticks));
        });
        Assert.Multiple(() => {
            Assert.That(PrintedReport.At(result, "nodes", "created"), Is.EqualTo(6));
            Assert.That(PrintedReport.At(result, "droppedOrganizations"), Is.EqualTo(new[] { 30L }));
            Assert.That(PrintedReport.At(result, "privateOnDefaultOwner"), Is.EqualTo(new[] { 30L }));
        });
        Assert.That(await instance.CreateNode("after"), Is.EqualTo(5000));
    }

    [Test, Parallelizable]
    public void Of_EveryFieldButTheVector_ChangesTheFingerprint() {
        static Node Sample() => new() {
            Id = 1, TypeId = 2, Name = "a", ContentType = "b", Content = [1], Substance = "c", Embedding = [1f], SkipEmbedding = false, Status = "d",
            Severity = 1, Refinement = "e", X = 1, Y = 2, OwnerId = 3, Access = NodeAccess.Read, RootNodeId = 4, Created = new(2029, 1, 1),
            LastUpdate = new(2029, 1, 2), OrganizationId = 5
        };
        string original = NodeFingerprint.Of(Sample(), "note");
        Dictionary<Type, object> others = new() {
            [typeof(long)] = 99L, [typeof(long?)] = 99L, [typeof(int?)] = 99, [typeof(string)] = "other", [typeof(byte[])] = new byte[] { 2 },
            [typeof(float[])] = new[] { 2f }, [typeof(bool)] = true, [typeof(double)] = 99.0, [typeof(NodeAccess)] = NodeAccess.Write,
            [typeof(DateTime)] = new DateTime(2031, 1, 1)
        };
        string[] notCompared = [nameof(Node.Embedding), nameof(Node.TypeId)];

        Assert.Multiple(() => {
            foreach (System.Reflection.PropertyInfo property in typeof(Node).GetProperties()) {
                Node changed = Sample();
                property.SetValue(changed, others[property.PropertyType]);
                Assert.That(NodeFingerprint.Of(changed, "note") == original, Is.EqualTo(notCompared.Contains(property.Name)), property.Name);
            }

            Assert.That(NodeFingerprint.Of(Sample(), "task"), Is.Not.EqualTo(original), "type name");
        });
    }

    [Test, Parallelizable]
    public async Task Run_SameReleaseAgain_WritesNothing() {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage package = Package((11, "first"), (12, "second"));
        string release = package.Write();
        IEntityManager database = instance.Entities;
        await ImportRun.Of(database, package, release);
        EntityManager watched = new(InterposingClient.Wrap(database.DBClient, out InterposingClient control));

        ImportReport report = await ImportRun.Of(watched, package, release);

        Assert.That(report.Nodes.Unchanged, Is.EqualTo(2));
        Assert.That(control.Writes, Is.Empty);
        Assert.That(report.NeedsAttention(), Is.False);
    }

    [Test, Parallelizable]
    public async Task ImportPackage_OnlyPackageChanged_Updates() {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage first = Package((11, "first"));
        await Import(instance, first);
        using ReleasedPackage second = Later((11, "corrected"));

        CliResult result = await Import(instance, second);

        Assert.That(PrintedReport.At(result, "nodes", "updated"), Is.EqualTo(1));
        Assert.That((await Stored(instance, 11)).Name, Is.EqualTo("corrected"));
    }

    [Test, Parallelizable]
    public async Task ImportPackage_ContentChangedInPackage_UpdatesTheBytes() {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage first = new();
        first.Node(11, "text");
        await Import(instance, first);
        using ReleasedPackage second = new() { ReleasedAt = "2030-06-01T08:00:00" };
        second.Node(11, "corrected text");

        CliResult result = await Import(instance, second);

        Assert.That(PrintedReport.At(result, "nodes", "updated"), Is.EqualTo(1));
        Assert.That((await Stored(instance, 11)).Content, Is.EqualTo(Encoding.UTF8.GetBytes("corrected text")));
    }

    [TestCase("as in package", "same", 0, "changedHere", TestName = "ImportPackage_OnlyInstanceChanged_KeepsAndCounts")]
    [TestCase("changed", "corrected", 3, "conflicts", TestName = "ImportPackage_BothChanged_KeepsAndReportsConflict")]
    [Parallelizable]
    public async Task ImportPackage_ChangedHere_Keeps(string _, string packageName, int exitCode, string group) {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage first = Package((11, "same"));
        await Import(instance, first);
        await Rename(instance, 11, "mine");
        using ReleasedPackage second = Later((11, packageName));

        CliResult result = await Import(instance, second, exitCode);

        Assert.That(PrintedReport.At(result, group, "nodes"), Is.EqualTo(new[] { 11L }));
        Assert.That((await Stored(instance, 11)).Name, Is.EqualTo("mine"));
    }

    [Test, Parallelizable]
    public async Task ImportPackage_SameChangeOnBothSides_RemembersItAsWritten() {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage first = Package((11, "first"));
        await Import(instance, first);
        await Rename(instance, 11, "agreed");
        using ReleasedPackage second = Later((11, "agreed"));
        await Import(instance, second);
        using ReleasedPackage third = Package((11, "next"));
        third.ReleasedAt = "2030-07-01T08:00:00";

        CliResult result = await Import(instance, third);

        Assert.That(PrintedReport.At(result, "nodes", "updated"), Is.EqualTo(1));
    }

    [Test, Parallelizable]
    public async Task ImportPackage_DeletedHere_StaysDeletedAndIsReported() {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage package = Package((11, "first"), (12, "second"));
        await Import(instance, package);
        await Delete(instance, 11);

        CliResult result = await Import(instance, package, 3);

        Assert.That(PrintedReport.At(result, "deletedHere", "nodes"), Is.EqualTo(new[] { 11L }));
        Assert.That(await instance.CountNodes(), Is.EqualTo(1));
    }

    static IEnumerable<TestCaseData> Changes() {
        TestCaseData Case(string field, Func<IEntityManager, Task> change) => new TestCaseData(change).SetName($"ImportPackage_{field}ChangedHere_Keeps");

        static Task<long> Edit(IEntityManager database, System.Linq.Expressions.Expression<Func<Node, bool>> value) =>
            database.Update<Node>().Set(value).Where(n => n.Id == 11).ExecuteAsync();

        yield return Case("Name", d => Edit(d, n => n.Name == "mine"));
        byte[] otherBytes = [9];
        yield return Case("Content", d => Edit(d, n => n.Content == otherBytes));
        yield return Case("ContentType", d => Edit(d, n => n.ContentType == "text/plain"));
        yield return Case("Type", d => Edit(d, n => n.TypeId == 999));
        yield return Case("Status", d => Edit(d, n => n.Status == "done"));
        yield return Case("Severity", d => Edit(d, n => n.Severity == 2));
        yield return Case("Refinement", d => Edit(d, n => n.Refinement == "raw"));
        yield return Case("Substance", d => Edit(d, n => n.Substance == "short"));
        yield return Case("Root", d => Edit(d, n => n.RootNodeId == 11));
        yield return Case("PositionX", d => Edit(d, n => n.X == 5.0));
        yield return Case("PositionY", d => Edit(d, n => n.Y == 5.0));
        yield return Case("Access", d => Edit(d, n => n.Access == NodeAccess.Read));
        yield return Case("SearchExclusion", d => Edit(d, n => n.SkipEmbedding == true));
        yield return Case("Owner", d => Edit(d, n => n.OwnerId == 2));
        yield return Case("Organization", d => Edit(d, n => n.OrganizationId == 3));
        yield return Case("Created", d => Edit(d, n => n.Created == new DateTime(2031, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
        yield return Case("LastUpdate", d => Edit(d, n => n.LastUpdate == new DateTime(2031, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
    }

    [TestCaseSource(nameof(Changes)), Parallelizable]
    public async Task ImportPackage_FieldChangedHere_Keeps(Func<IEntityManager, Task> change) {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage first = new();
        first.Node(11, "text");
        await Import(instance, first);
        await change(instance.Entities);
        Node changed = await Stored(instance, 11);
        using ReleasedPackage second = new() { ReleasedAt = "2030-06-01T08:00:00" };
        second.Node(11, "corrected text");

        CliResult result = await Import(instance, second, 3);

        Assert.That(PrintedReport.At(result, "conflicts", "nodes"), Is.EqualTo(new[] { 11L }));
        Assert.That(PrintedReport.At(result, "nodes", "updated"), Is.EqualTo(0));
        Node kept = await Stored(instance, 11);
        Assert.That((NodeFingerprint.Of(kept, null), kept.TypeId), Is.EqualTo((NodeFingerprint.Of(changed, null), changed.TypeId)));
    }

    [TestCase(ImportBackend.Sqlite)]
    [TestCase(ImportBackend.Postgres, Explicit = true, Category = "PostgresManual", Reason = "requires POSTGRES_CONNECTION")]
    [Parallelizable]
    public async Task Run_NodeChangedBetweenCheckAndWrite_KeepsAndReports(ImportBackend backend) {
        using ImportInstance instance = await Prepared(backend);
        using ReleasedPackage first = Package((11, "first"));
        await Import(instance, first);
        using ReleasedPackage second = Later((11, "corrected"));
        string release = second.Write();
        EntityManager watched = new(InterposingClient.Wrap(instance.Entities.DBClient, out InterposingClient control));
        control.OnTransaction = () => {
            control.OnTransaction = null;
            Rename(instance, 11, "mine").GetAwaiter().GetResult();
        };

        ImportReport report = await ImportRun.Of(watched, second, release);

        Assert.That(control.OnTransaction, Is.Null);
        Assert.That(report.Conflicts.Nodes, Is.EqualTo(new[] { 11L }));
        Assert.That(report.Nodes.Updated, Is.Zero);
        Assert.That((await Stored(instance, 11)).Name, Is.EqualTo("mine"));
    }

    [TestCase(ImportBackend.Sqlite)]
    [TestCase(ImportBackend.Postgres, Explicit = true, Category = "PostgresManual", Reason = "requires POSTGRES_CONNECTION")]
    [Parallelizable]
    public async Task Run_WrittenValueDiffers_UndoesTheNodeAndNamesIt(ImportBackend backend) {
        using ImportInstance instance = await Prepared(backend);
        using ReleasedPackage package = Package((11, "first"), (12, "second"));
        string release = package.Write();
        EntityManager watched = new(InterposingClient.Wrap(instance.Entities.DBClient, out InterposingClient control));
        control.OnStatement = (_, parameters) => {
            int index = Array.IndexOf(parameters, "second");
            if (index >= 0)
                parameters[index] = "altered";
        };

        InvalidOperationException failure = Assert.ThrowsAsync<InvalidOperationException>(() => ImportRun.Of(watched, package, release))!;

        Assert.That(ImportError.Describe(failure), Is.EqualTo("InvalidOperationException node 12"));
        Assert.That((await Stored(instance, 11)).Name, Is.EqualTo("first"));
        Assert.That(await instance.CountNodes(), Is.EqualTo(1));
    }

    [Test, Parallelizable]
    public async Task Run_AbortedAfterTwoNodes_NextRunCompletes() {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage package = Package((11, "first"), (12, "second"), (13, "third"));
        string release = package.Write();
        EntityManager watched = new(InterposingClient.Wrap(instance.Entities.DBClient, out InterposingClient control));
        control.OnStatement = (_, parameters) => {
            if (parameters.Contains("third"))
                throw new IOException("stopped");
        };
        Assert.That(async () => await ImportRun.Of(watched, package, release), Throws.InstanceOf<Exception>());
        Assert.That(await instance.CountNodes(), Is.EqualTo(2));

        ImportReport report = await ImportRun.Of(instance.Entities, package, release);

        Assert.That((report.Nodes.Created, report.Nodes.Unchanged, report.NeedsAttention()), Is.EqualTo((1, 2, false)));
        Assert.That((await Stored(instance, 13)).Name, Is.EqualTo("third"));
        Assert.That((await Stored(instance, 13)).LastUpdate.Ticks, Is.EqualTo((await Stored(instance, 11)).LastUpdate.Ticks));
    }

    [Test, Parallelizable]
    public async Task ImportPackage_NumberTakenHere_RefusesAndWritesNothing() {
        using ImportInstance instance = await Prepared();
        await instance.Entities.Insert<Node>().Columns(n => n.Id, n => n.TypeId, n => n.Name).Values(11L, 1L, "foreign").ExecuteAsync();
        using ReleasedPackage package = Package((11, "first"), (12, "second"));

        await Refused(instance, package, "number_taken: 11");

        Assert.That(await instance.CountNodes(), Is.EqualTo(1));
    }

    [Test, Parallelizable]
    public async Task ImportPackage_OtherCreationDate_Refuses() {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage first = Package((11, "first"));
        await Import(instance, first);
        using ReleasedPackage second = Later((11, "first"), (12, "second"));
        second.Nodes[0]["created"] = "2027-07-07T07:07:07";

        await Refused(instance, second, "other_source: 11");

        Assert.That(await instance.CountNodes(), Is.EqualTo(1));
    }

    [TestCase("changed", 2, TestName = "ImportPackage_NodeOfAnotherPartWithDifference_Refuses")]
    [TestCase("first", 0, TestName = "ImportPackage_NodeOfAnotherPartEqual_IsAccepted")]
    [Parallelizable]
    public async Task ImportPackage_NodeOfAnotherPart_MustBeEqual(string name, int exitCode) {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage first = Package((11, "first"));
        await Import(instance, first);
        using ReleasedPackage second = Package((11, name));
        second.Part = "meadow";

        CliResult result = await Import(instance, second, exitCode);

        Assert.That(result.StdErr.Contains("other_part: 11"), Is.EqualTo(exitCode == 2));
        Assert.That((await Stored(instance, 11)).Name, Is.EqualTo("first"));
    }

    [TestCase("2030-04-01T08:00:00", TestName = "ImportPackage_OlderRelease_Refuses")]
    [TestCase("2030-05-01T08:00:00", TestName = "ImportPackage_OtherReleaseOfTheSameTime_Refuses")]
    [Parallelizable]
    public async Task ImportPackage_NotNewerRelease_Refuses(string releasedAt) {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage first = Package((11, "censored"));
        await Import(instance, first);
        using ReleasedPackage older = Package((11, "uncensored"));
        older.ReleasedAt = releasedAt;

        await Refused(instance, older, "older_release:");

        Assert.That((await Stored(instance, 11)).Name, Is.EqualTo("censored"));
    }

    [Test, Parallelizable]
    public async Task ImportPackage_OlderThanAnAbortedRelease_Refuses() {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage newer = Later((11, "censored"));
        string release = newer.Write();
        EntityManager watched = new(InterposingClient.Wrap(instance.Entities.DBClient, out InterposingClient control));
        control.OnStatement = (_, parameters) => {
            if (parameters.Contains("censored"))
                throw new IOException("stopped");
        };
        Assert.That(async () => await ImportRun.Of(watched, newer, release), Throws.InstanceOf<Exception>());
        Assert.That(await instance.CountNodes(), Is.Zero);
        using ReleasedPackage older = Package((11, "uncensored"));

        await Refused(instance, older, "older_release:");

        Assert.That(await instance.CountNodes(), Is.Zero);
    }

    [Test, Parallelizable]
    public async Task ImportPackage_MappedDefaultAndMissingOwner_AreWrittenAndReported() {
        using ImportInstance instance = await Prepared(ImportBackend.Sqlite, "7:2");
        using ReleasedPackage package = Package((11, "mapped"), (12, "nobody"), (13, "private"));
        package.Nodes[1]["ownerId"] = 0L;
        package.Nodes[2]["ownerId"] = 8L;
        package.Nodes[2]["access"] = "None";

        CliResult result = await Import(instance, package);

        Dictionary<string, object>[] owners = ((object[])PrintedReport.At(result, "owners")!).Cast<Dictionary<string, object>>().ToArray();
        Assert.Multiple(async () => {
            Assert.That(owners.Select(o => (o["oldId"], o["newId"], o["nodes"], o["defaulted"])),
                Is.EqualTo(new (object, object, object, object)[] { (0L, 1L, 1L, true), (7L, 2L, 1L, false), (8L, 1L, 1L, true) }));
            Assert.That(PrintedReport.At(result, "privateOnDefaultOwner"), Is.EqualTo(new[] { 13L }));
            Assert.That((await Stored(instance, 11)).OwnerId, Is.EqualTo(2));
            Assert.That((await Stored(instance, 12)).OwnerId, Is.EqualTo(1));
        });
    }

    [Test, Parallelizable]
    public async Task ImportPackage_MappedUserGone_Refuses() {
        using ImportInstance instance = await Prepared(ImportBackend.Sqlite, "7:2");
        await instance.Entities.Delete<Backend.Models.Users.User>().Where(u => u.Id == 2).ExecuteAsync();
        using ReleasedPackage package = Package((11, "first"));

        await Refused(instance, package, "unknown_user: no user with id 2");

        Assert.That(await instance.CountNodes(), Is.Zero);
    }

    static IEnumerable<TestCaseData> Stale() {
        TestCaseData Case(string field, object value) => new TestCaseData(field, value).SetName($"Write_{field}Changed_EmptiesTheVector");
        yield return Case("name", "renamed");
        yield return Case("contentType", "text/plain");
        yield return Case("skipEmbedding", true);
    }

    [TestCaseSource(nameof(Stale)), Parallelizable]
    public async Task Write_SearchTextChanged_EmptiesTheVector(string field, object value) {
        using ImportInstance instance = await Prepared(ImportBackend.Sqlite);
        using ReleasedPackage first = Package((11, "text"));
        await Import(instance, first);
        await instance.Entities.DBClient.NonQueryAsync("UPDATE node SET embedding = x'0102'");
        using ReleasedPackage second = Package((11, "text"));
        second.ReleasedAt = "2030-06-01T08:00:00";
        second.Nodes[0][field] = value;

        await Import(instance, second);

        Assert.That(await instance.Entities.Load<Node>(DB.Count()).Where(n => n.Embedding == null).ExecuteScalarAsync<long>(), Is.EqualTo(1));
    }

    [Test, Parallelizable]
    public async Task Write_UpdatedNode_RecordsTheChange() {
        using ImportInstance instance = await Prepared(ImportBackend.Sqlite);
        using ReleasedPackage first = Package((11, "text"));
        await Import(instance, first);
        using ReleasedPackage second = Package((11, "text"));
        second.ReleasedAt = "2030-06-01T08:00:00";
        second.Nodes[0]["name"] = "renamed";
        RecordingObserver observer = new();

        await ImportRun.Of(instance.Entities, second, second.Write(), observer);

        Assert.That(observer.Changes.Select(c => (c.Before.Name, c.After.Name)), Is.EqualTo(new[] { ("text", "renamed") }));
    }

    [Test, Explicit("requires POSTGRES_CONNECTION"), Category("PostgresManual"), Parallelizable]
    public async Task ImportPackage_NegativeZeroPositionOnPostgres_IsKept() {
        using ImportInstance instance = await Prepared(ImportBackend.Postgres);
        using ReleasedPackage package = Package((11, "text"));
        package.Nodes[0]["x"] = "ODD";
        package.AlterText = text => text.Replace("\"ODD\"", "-0.0");

        await Import(instance, package);

        Assert.That(double.IsNegative((await Stored(instance, 11)).X), Is.True);
    }
}
