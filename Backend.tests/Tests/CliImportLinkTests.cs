using Backend.Models.Imports;
using Backend.Models.Nodes;
using Backend.Services.Imports;
using Backend.tests.Fixtures;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>
/// imports the links and roots of released packages
/// </summary>
[TestFixture, Parallelizable]
public class CliImportLinkTests {

    static async Task<ImportInstance> Prepared(ImportBackend backend = ImportBackend.Sqlite) {
        ImportInstance instance = new(backend);
        long user = await instance.AddUser("importer");
        CliResult result = await instance.Run("prepare-import", "--first-new-id", "5000", "--default-owner", user.ToString());
        Assert.That(result.ExitCode, Is.Zero, result.StdErr);
        return instance;
    }

    static async Task<CliResult> Import(ImportInstance instance, ReleasedPackage package, int exitCode = 0) {
        CliResult result = await instance.Run("import-package", package.Folder, "--release", package.Write());
        Assert.That(result.ExitCode, Is.EqualTo(exitCode), result.StdErr);
        return result;
    }

    static ReleasedPackage Linked(string linkType = "Unidirectional", string? context = "feeds", string releasedAt = "2030-05-01T08:00:00") {
        ReleasedPackage package = new() { ReleasedAt = releasedAt };
        package.Node(11);
        package.Node(12);
        package.Link(11, 12, linkType, context);
        return package;
    }

    static async Task<(long Source, long Target, LinkType Type, string? Context)[]> Links(ImportInstance instance) {
        List<(long, long, LinkType, string?)> links = [];
        await foreach (NodeLink link in instance.Entities.Load<NodeLink>(l => l.SourceId, l => l.TargetId, l => l.LinkType, l => l.Context).ExecuteEntitiesAsync())
            links.Add((link.SourceId, link.TargetId, link.LinkType, link.Context));
        return links.ToArray();
    }

    static (long, long)[] Pairs(CliResult result, params string[] path) =>
        ((object[])PrintedReport.At(result, path)!).Cast<Dictionary<string, object>>().Select(p => ((long)p["sourceId"], (long)p["targetId"])).ToArray();

    static Task Relabel(ImportInstance instance, string label) =>
        instance.Entities.Update<NodeLink>().Set(l => l.Context == label).Where(l => l.SourceId == 11).ExecuteAsync();

    static Task Unlink(ImportInstance instance) => instance.Entities.Delete<NodeLink>().Where(l => l.SourceId == 11).ExecuteAsync();

    static Task Link(ImportInstance instance, string label) =>
        instance.Entities.Insert<NodeLink>().Columns(l => l.SourceId, l => l.TargetId, l => l.LinkType, l => l.Context)
                .Values(11L, 12L, LinkType.Unidirectional, label).ExecuteAsync();

    [TestCase(ImportBackend.Sqlite)]
    [TestCase(ImportBackend.Postgres, Explicit = true, Category = "PostgresManual", Reason = "requires POSTGRES_CONNECTION")]
    [Parallelizable]
    public async Task ImportPackage_NewLink_IsCreatedWithDirectionAndLabel(ImportBackend backend) {
        using ImportInstance instance = await Prepared(backend);
        using ReleasedPackage package = Linked();

        CliResult result = await Import(instance, package);

        Assert.That(await Links(instance), Is.EqualTo(new[] { (11L, 12L, LinkType.Unidirectional, (string?)"feeds") }));
        Assert.That(PrintedReport.At(result, "links", "created"), Is.EqualTo(1));
    }

    [Test, Parallelizable]
    public async Task ImportPackage_LinkChangedInPackage_Updates() {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage first = Linked();
        await Import(instance, first);
        using ReleasedPackage second = Linked("Bidirectional", null, "2030-06-01T08:00:00");

        CliResult result = await Import(instance, second);

        Assert.That(PrintedReport.At(result, "links", "updated"), Is.EqualTo(1));
        Assert.That(await Links(instance), Is.EqualTo(new[] { (11L, 12L, LinkType.Bidirectional, (string?)null) }));
    }

    [TestCase("feeds", 0, "changedHere", TestName = "ImportPackage_LinkChangedHere_Keeps")]
    [TestCase("drinks", 3, "conflicts", TestName = "ImportPackage_LinkChangedOnBothSides_KeepsAndReports")]
    [Parallelizable]
    public async Task ImportPackage_LinkRelabelledHere_Keeps(string packageLabel, int exitCode, string group) {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage first = Linked();
        await Import(instance, first);
        await Relabel(instance, "mine");
        using ReleasedPackage second = Linked(context: packageLabel, releasedAt: "2030-06-01T08:00:00");

        CliResult result = await Import(instance, second, exitCode);

        Assert.That(Pairs(result, group, "links"), Is.EqualTo(new[] { (11L, 12L) }));
        Assert.That((await Links(instance)).Single().Context, Is.EqualTo("mine"));
    }

    [Test, Parallelizable]
    public async Task ImportPackage_LinkDeletedHere_StaysDeleted() {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage package = Linked();
        await Import(instance, package);
        await Unlink(instance);

        CliResult result = await Import(instance, package, 3);

        Assert.That(Pairs(result, "deletedHere", "links"), Is.EqualTo(new[] { (11L, 12L) }));
        Assert.That(await Links(instance), Is.Empty);
    }

    [Test, Parallelizable]
    public async Task ImportPackage_EndDeletedHere_CreatesNoLinkAndReports() {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage package = Linked();
        await Import(instance, package);
        await Unlink(instance);
        await instance.Entities.Delete<Node>().Where(n => n.Id == 12).ExecuteAsync();

        CliResult result = await Import(instance, package, 3);

        Assert.That(Pairs(result, "deletedHere", "links"), Is.EqualTo(new[] { (11L, 12L) }));
        Assert.That(await Links(instance), Is.Empty);
    }

    [TestCase("feeds", 0, TestName = "ImportPackage_EqualLinkMadeHere_IsTakenIntoTheMemory")]
    [TestCase("mine", 3, TestName = "ImportPackage_DifferentLinkMadeHere_IsKeptAndReported")]
    [Parallelizable]
    public async Task ImportPackage_LinkMadeHere_Keeps(string label, int exitCode) {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage unlinked = new();
        unlinked.Node(11);
        unlinked.Node(12);
        await Import(instance, unlinked);
        await Link(instance, label);
        using ReleasedPackage linked = Linked(releasedAt: "2030-06-01T08:00:00");

        CliResult result = await Import(instance, linked, exitCode);

        Assert.That((await Links(instance)).Single().Context, Is.EqualTo(label));
        Assert.That(Pairs(result, "conflicts", "links"), Has.Length.EqualTo(exitCode == 0 ? 0 : 1));
        Assert.That(await instance.Entities.Load<ImportedLink>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(exitCode == 0 ? 1 : 0));
    }

    static ReleasedPackage FirstPart() {
        ReleasedPackage package = new() { Part = "orchard" };
        package.Node(11);
        package.Node(12)["rootNodeId"] = 21L;
        package.BorderLink(11, 21, 11, "Unidirectional", "feeds");
        return package;
    }

    static ReleasedPackage SecondPart() {
        ReleasedPackage package = new() { Part = "meadow" };
        package.Node(21);
        package.Node(22)["rootNodeId"] = 11L;
        package.BorderLink(11, 21, 21, "Unidirectional", "feeds");
        return package;
    }

    [TestCase(ImportBackend.Sqlite)]
    [TestCase(ImportBackend.Postgres, Explicit = true, Category = "PostgresManual", Reason = "requires POSTGRES_CONNECTION")]
    [Parallelizable]
    public async Task ImportPackage_PartsLinkedWithEachOther_LinkAppearsWithTheSecond(ImportBackend backend) {
        using ImportInstance instance = await Prepared(backend);
        using ReleasedPackage first = FirstPart();
        using ReleasedPackage second = SecondPart();

        CliResult before = await Import(instance, first);
        Assert.That(Pairs(before, "droppedLinks"), Is.EqualTo(new[] { (11L, 21L) }));
        Assert.That(await Links(instance), Is.Empty);
        CliResult after = await Import(instance, second);

        Assert.That(await Links(instance), Is.EqualTo(new[] { (11L, 21L, LinkType.Unidirectional, (string?)"feeds") }));
        Assert.That(Pairs(after, "droppedLinks"), Is.Empty);
        Assert.That((await instance.Entities.Load<Node>(n => n.RootNodeId).Where(n => n.Id == 22).ExecuteEntityAsync()).RootNodeId, Is.EqualTo(11));
    }

    [Test, Parallelizable]
    public async Task ImportPackage_OuterEndLeftOut_DropsTheLinkAndEmptiesTheRoot() {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage first = FirstPart();
        await Import(instance, first);
        using ReleasedPackage second = SecondPart();
        second.LeftOut.Add(11);

        CliResult result = await Import(instance, second, 3);

        Assert.That(PrintedReport.At(result, "withdrawn"), Is.EqualTo(new[] { 11L }));
        Assert.That(Pairs(result, "droppedLinks"), Is.EqualTo(new[] { (11L, 21L) }));
        Assert.That(await Links(instance), Is.Empty);
        Assert.That((await instance.Entities.Load<Node>(n => n.RootNodeId).Where(n => n.Id == 22).ExecuteEntityAsync()).RootNodeId, Is.Null);
    }

    [Test, Parallelizable]
    public async Task ImportPackage_RootArrivedLater_IsFilledInBySameRelease() {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage first = FirstPart();
        using ReleasedPackage second = SecondPart();
        CliResult before = await Import(instance, first);
        Assert.That(((object[])PrintedReport.At(before, "emptiedRoots")!).Cast<Dictionary<string, object>>().Select(r => (r["node"], r["root"])),
            Is.EqualTo(new (object, object)[] { (12L, 21L) }));
        await Import(instance, second);

        CliResult again = await Import(instance, first);

        Assert.That(PrintedReport.At(again, "nodes", "updated"), Is.EqualTo(1));
        Assert.That((await instance.Entities.Load<Node>(n => n.RootNodeId).Where(n => n.Id == 12).ExecuteEntityAsync()).RootNodeId, Is.EqualTo(21));
    }

    [Test, Parallelizable]
    public async Task Run_AbortedBetweenNodesAndLinks_NextRunCompletes() {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage package = Linked();
        string release = package.Write();
        EntityManager watched = new(InterposingClient.Wrap(instance.Entities.DBClient, out InterposingClient control));
        control.OnStatement = (_, parameters) => {
            if (parameters.Contains("feeds"))
                throw new IOException("stopped");
        };
        Assert.That(async () => await ImportRun.Of(watched, package, release), Throws.InstanceOf<Exception>());
        Assert.That((await instance.CountNodes(), (await Links(instance)).Length), Is.EqualTo((2L, 0)));

        ImportReport report = await ImportRun.Of(instance.Entities, package, release);

        Assert.That((report.Nodes.Unchanged, report.Links.Created), Is.EqualTo((2, 1)));
        Assert.That(await Links(instance), Is.EqualTo(new[] { (11L, 12L, LinkType.Unidirectional, (string?)"feeds") }));
    }

    const string Earlier = "2030-05-01T08:00:00", Middle = "2030-06-01T08:00:00", Latest = "2030-07-01T08:00:00";

    static ReleasedPackage Shared(string part, string releasedAt, string? label, string linkType = "Unidirectional") {
        ReleasedPackage package = new() { Part = part, ReleasedAt = releasedAt };
        package.Node(11);
        package.Node(12);
        package.Link(11, 12, linkType, label);
        return package;
    }

    static async Task<List<string>> LinkWrites(ImportInstance instance, ReleasedPackage package) {
        EntityManager watched = new(InterposingClient.Wrap(instance.Entities.DBClient, out InterposingClient control));
        await ImportRun.Of(watched, package, package.Write());
        return control.Writes.Where(w => w.Contains("link", StringComparison.OrdinalIgnoreCase)).ToList();
    }

    static async Task<(string?, long)> Remembered(ImportInstance instance) {
        ImportedLink memory = await instance.Entities.Load<ImportedLink>().ExecuteEntityAsync();
        return (memory.Context, memory.ReleasedAt);
    }

    static long Ticks(string releasedAt) => DateTime.Parse(releasedAt, System.Globalization.CultureInfo.InvariantCulture).Ticks;

    [TestCase(ImportBackend.Sqlite)]
    [TestCase(ImportBackend.Postgres, Explicit = true, Category = "PostgresManual", Reason = "requires POSTGRES_CONNECTION")]
    [Parallelizable]
    public async Task ImportPackage_OlderReleaseOfAnotherPart_KeepsTheNewerLabel(ImportBackend backend) {
        using ImportInstance instance = await Prepared(backend);
        using ReleasedPackage newer = Shared("meadow", Middle, "clean");
        using ReleasedPackage older = Shared("orchard", Earlier, "uncensored");
        await Import(instance, newer);

        CliResult result = await Import(instance, older);

        Assert.That((await Links(instance)).Single().Context, Is.EqualTo("clean"));
        Assert.That(Pairs(result, "olderLinks"), Is.EqualTo(new[] { (11L, 12L) }));
        Assert.That(PrintedReport.At(result, "links", "updated"), Is.EqualTo(0));
        Assert.That(await Remembered(instance), Is.EqualTo(((string?)"clean", Ticks(Middle))));
    }

    [TestCase(ImportBackend.Sqlite)]
    [TestCase(ImportBackend.Postgres, Explicit = true, Category = "PostgresManual", Reason = "requires POSTGRES_CONNECTION")]
    [Parallelizable]
    public async Task ImportPackage_RepeatedAfterTheOtherPart_FillsTheRootAndWritesNoLink(ImportBackend backend) {
        using ImportInstance instance = await Prepared(backend);
        using ReleasedPackage first = FirstPart();
        first.Border[0]["context"] = "uncensored";
        using ReleasedPackage second = SecondPart();
        second.ReleasedAt = Middle;
        second.Border[0]["context"] = "clean";
        await Import(instance, first);
        await Import(instance, second);

        CliResult again = await Import(instance, first);

        Assert.That(PrintedReport.At(again, "nodes", "updated"), Is.EqualTo(1));
        Assert.That(Pairs(again, "olderLinks"), Is.EqualTo(new[] { (11L, 21L) }));
        Assert.That((await Links(instance)).Single().Context, Is.EqualTo("clean"));
        Assert.That((await instance.Entities.Load<Node>(n => n.RootNodeId).Where(n => n.Id == 12).ExecuteEntityAsync()).RootNodeId, Is.EqualTo(21));
    }

    [Test, Parallelizable]
    public async Task Run_EarlierReleaseAgainAfterAnotherPart_WritesNoLink() {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage first = Shared("orchard", Earlier, "uncensored");
        using ReleasedPackage second = Shared("meadow", Middle, "clean");
        await Import(instance, first);
        await Import(instance, second);

        EntityManager watched = new(InterposingClient.Wrap(instance.Entities.DBClient, out InterposingClient control));
        ImportReport report = await ImportRun.Of(watched, first, first.Write());

        Assert.That(control.Writes, Is.Empty);
        Assert.That(report.OlderLinks, Has.Count.EqualTo(1));
        Assert.That(report.NeedsAttention(), Is.False);
        Assert.That((await Links(instance)).Single().Context, Is.EqualTo("clean"));
    }

    [Test, Parallelizable]
    public async Task ImportPackage_SameLabelThenOlderThirdRelease_Keeps() {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage first = Shared("orchard", Earlier, "clean");
        using ReleasedPackage second = Shared("meadow", Latest, "clean");
        using ReleasedPackage third = Shared("heath", Middle, "other");
        await Import(instance, first);
        await Import(instance, second);
        Assert.That(await Remembered(instance), Is.EqualTo(((string?)"clean", Ticks(Latest))));

        CliResult result = await Import(instance, third);

        Assert.That(Pairs(result, "olderLinks"), Is.EqualTo(new[] { (11L, 12L) }));
        Assert.That((await Links(instance)).Single().Context, Is.EqualTo("clean"));
    }

    [Test, Parallelizable]
    public async Task ImportPackage_TwoPartsOfTheSameTime_KeepsTheFirstAndReports() {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage first = Shared("orchard", Earlier, "one");
        using ReleasedPackage second = Shared("meadow", Earlier, "two");
        await Import(instance, first);

        CliResult result = await Import(instance, second, 3);

        Assert.That(Pairs(result, "conflicts", "links"), Is.EqualTo(new[] { (11L, 12L) }));
        Assert.That((await Links(instance)).Single().Context, Is.EqualTo("one"));
    }

    [TestCase("mine", "changedHere", 0, TestName = "ImportPackage_OlderReleaseEqualToAChangeMadeHere_WritesNothing")]
    [TestCase("clean", "changedHere", 1, TestName = "ImportPackage_OlderReleaseEqualToTheMemory_CountsAsChangedHere")]
    [Parallelizable]
    public async Task ImportPackage_OlderReleaseAfterAChangeHere_Keeps(string olderLabel, string group, int expected) {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage newer = Shared("meadow", Middle, "clean");
        await Import(instance, newer);
        await Relabel(instance, "mine");
        using ReleasedPackage older = Shared("orchard", Earlier, olderLabel);

        CliResult result = await Import(instance, older);

        Assert.That(Pairs(result, group, "links"), Has.Length.EqualTo(expected));
        Assert.That(Pairs(result, "olderLinks"), Is.Empty);
        Assert.That((await Links(instance)).Single().Context, Is.EqualTo("mine"));
        Assert.That(await Remembered(instance), Is.EqualTo(((string?)"clean", Ticks(Middle))));
    }

    [TestCase(null, "", TestName = "ImportPackage_LabelFromNoneToEmpty_Updates")]
    [TestCase("", null, TestName = "ImportPackage_LabelFromEmptyToNone_Updates")]
    [Parallelizable]
    public async Task ImportPackage_LabelNoneOrEmpty_AreDifferent(string? before, string? after) {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage first = Shared("orchard", Earlier, before);
        await Import(instance, first);
        using ReleasedPackage second = Shared("orchard", Middle, after);

        CliResult result = await Import(instance, second);

        Assert.That(PrintedReport.At(result, "links", "updated"), Is.EqualTo(1));
        Assert.That((await Links(instance)).Single().Context, Is.EqualTo(after));
        Assert.That(await Remembered(instance), Is.EqualTo((after, Ticks(Middle))));
    }

    [Test, Parallelizable]
    public async Task ImportPackage_OnlyTheDirectionTurned_Updates() {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage first = Shared("orchard", Earlier, "feeds");
        await Import(instance, first);
        using ReleasedPackage second = Shared("orchard", Middle, "feeds");
        second.Links[0]["sourceId"] = 12L;
        second.Links[0]["targetId"] = 11L;

        CliResult result = await Import(instance, second);

        Assert.That(PrintedReport.At(result, "links", "updated"), Is.EqualTo(1));
        Assert.That(await Links(instance), Is.EqualTo(new[] { (12L, 11L, LinkType.Unidirectional, (string?)"feeds") }));
    }

    [Test, Parallelizable]
    public async Task Write_NewAndChangedLink_RecordsTheChangeForBothEnds() {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage first = Shared("orchard", Earlier, "feeds");
        using ReleasedPackage second = Shared("orchard", Middle, "drinks");
        RecordingObserver observer = new();

        await ImportRun.Of(instance.Entities, first, first.Write(), observer);
        await ImportRun.Of(instance.Entities, second, second.Write(), observer);

        Assert.That(observer.Changes.Where(c => c.LinkChange != null).Select(c => (c.After.Id, c.LinkChange)),
            Is.EqualTo(new[] { (11L, "Link added"), (12L, "Link added"), (11L, "Link changed"), (12L, "Link changed") }));
    }

    [Test, Parallelizable]
    public async Task Write_LinkReadBackDiffers_UndoesTheLink() {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage package = Shared("orchard", Earlier, "feeds");
        string release = package.Write();
        EntityManager watched = new(InterposingClient.Wrap(instance.Entities.DBClient, out InterposingClient control));
        control.OnStatement = (statement, parameters) => {
            int index = Array.IndexOf(parameters, "feeds");
            if (index >= 0 && statement.StartsWith("INSERT") && statement.Contains("nodelink"))
                parameters[index] = "altered";
        };

        InvalidOperationException failure = Assert.ThrowsAsync<InvalidOperationException>(() => ImportRun.Of(watched, package, release))!;

        Assert.That(ImportError.Describe(failure), Is.EqualTo("InvalidOperationException link 11-12"));
        Assert.That(await Links(instance), Is.Empty);
        Assert.That(await instance.Entities.Load<ImportedLink>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
    }

    [Test, Parallelizable]
    public async Task Write_EndDeletedAfterTheCheck_CreatesNoLinkAndReports() {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage package = Shared("orchard", Earlier, "feeds");
        string release = package.Write();
        EntityManager watched = new(InterposingClient.Wrap(instance.Entities.DBClient, out InterposingClient control));
        control.OnTransaction = () => {
            if (instance.CountNodes().GetAwaiter().GetResult() != 2)
                return;
            control.OnTransaction = null;
            instance.Entities.Delete<Node>().Where(n => n.Id == 12).ExecuteAsync().GetAwaiter().GetResult();
        };

        ImportReport report = await ImportRun.Of(watched, package, release);

        Assert.That(control.OnTransaction, Is.Null);
        Assert.That(report.DeletedHere.Links.Select(l => (l.SourceId, l.TargetId)), Is.EqualTo(new[] { (11L, 12L) }));
        Assert.That(report.Links.Created, Is.Zero);
        Assert.That(await Links(instance), Is.Empty);
    }
}
