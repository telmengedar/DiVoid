using System.Text;
using Backend.Models;
using Backend.Models.Imports;
using Backend.Services.Imports;
using Backend.Models.Nodes;
using Pooshit.Ocelot.Schemas;
using Backend.tests.Fixtures;

namespace Backend.tests.Tests;

/// <summary>
/// runs the built backend executable with packages it has to refuse
/// </summary>
[TestFixture, Parallelizable]
public class CliImportPackageRefusalTests {

    static async Task<ImportInstance> Prepared() {
        ImportInstance instance = new();
        long user = await instance.AddUser("importer");
        CliResult result = await instance.Run("prepare-import", "--first-new-id", "5000", "--default-owner", user.ToString());
        Assert.That(result.ExitCode, Is.Zero, result.StdErr);
        return instance;
    }

    static ReleasedPackage Sample() {
        ReleasedPackage package = new();
        package.Node(11, "first");
        package.Node(12);
        package.Link(11, 12);
        package.BorderLink(12, 900, 12);
        return package;
    }

    static Task<CliResult> Check(ImportInstance instance, ReleasedPackage package, string release) =>
        instance.Run("import-package", package.Folder, "--release", release, "--check");

    static async Task AssertRefused(ImportInstance instance, ReleasedPackage package, string release, string reason) {
        CliResult result = await Check(instance, package, release);

        Assert.That(result.StdErr, Does.Contain(reason));
        Assert.That(result.ExitCode, Is.EqualTo(2), result.StdErr);
        Assert.That(result.StdOut, Is.Empty);
        Assert.That(await instance.CountNodes(), Is.Zero);
    }

    [Test, Parallelizable]
    public async Task ImportPackage_SoundPackage_IsAccepted() {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage package = Sample();

        CliResult result = await Check(instance, package, package.Write());

        Assert.That(result.ExitCode, Is.Zero, result.StdErr);
        Assert.Multiple(() => {
            Assert.That(PrintedReport.At(result, "part"), Is.EqualTo("orchard"));
            Assert.That(PrintedReport.At(result, "nodes", "inPackage"), Is.EqualTo(2));
            Assert.That(PrintedReport.At(result, "links", "inPackage"), Is.EqualTo(1));
        });
    }

    [Test, Parallelizable]
    public async Task ImportPackage_UnpreparedDatabaseWithNode_RefusesAndLeavesFileUnchanged() {
        using ImportInstance instance = new();
        SchemaService schema = new(instance.Entities.DBClient);
        await schema.CreateOrUpdateSchema<Node>(null);
        await instance.Entities.Insert<Node>().Columns(n => n.TypeId, n => n.Name).Values(1L, "kept").ExecuteAsync();
        using ReleasedPackage package = Sample();
        string release = package.Write();
        byte[] before = File.ReadAllBytes(instance.DatabaseFile);

        CliResult result = await Check(instance, package, release);

        Assert.That(result.ExitCode, Is.EqualTo(2), result.StdErr);
        Assert.That(result.StdErr, Does.Contain("not_prepared:"));
        Assert.That(File.ReadAllBytes(instance.DatabaseFile), Is.EqualTo(before));
        Assert.That(await schema.ExistsSchema<Metadata>(null), Is.False);
    }

    [Test, Parallelizable]
    public async Task ImportPackage_NoReleaseMark_Refuses() {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage package = Sample();
        string release = package.Write();
        File.Delete(Path.Combine(package.Folder, "release.json"));

        await AssertRefused(instance, package, release, "package_files:");
    }

    [Test, Parallelizable]
    public async Task ImportPackage_OtherChecksumInCall_Refuses() {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage package = Sample();
        package.Write();

        await AssertRefused(instance, package, new string('b', 64), "release_checksum:");
    }

    static IEnumerable<TestCaseData> Marks() {
        TestCaseData Case(string name, Action<Dictionary<string, object?>> alter, string reason) =>
            new TestCaseData(alter, reason).SetName($"ImportPackage_{name}_Refuses");

        yield return Case("CheckNotEqual", m => m["checks"] = new object[] { new Dictionary<string, object?> { ["name"] = "finds", ["expected"] = 0L, ["actual"] = 1L } }, "a check is not equal");
        yield return Case("NoChecks", m => m["checks"] = Array.Empty<object>(), "there are no checks");
        yield return Case("NodesInNotAddingUp", m => m["nodesIn"] = 3L, "count_differs: nodesIn");
        yield return Case("ReleasedIdLeftOut", m => { m["leftOut"] = new[] { 11L }; m["nodesIn"] = 3L; }, "released_and_left_out: 11");
        yield return Case("LeftOutTwice", m => { m["leftOut"] = new[] { 30L, 30L }; m["nodesIn"] = 4L; }, "names an id twice");
        yield return Case("FieldMissingInMark", m => m.Remove("part"), "field 'part' is missing");
        yield return Case("UnknownFieldInMark", m => m["extra"] = 1L, "unknown field");
        yield return Case("ManifestChecksumWrong", m => m["manifestSha256"] = new string('c', 64), "manifestSha256");
        yield return Case("SourceChecksumMalformed", m => m["sourceManifestSha256"] = new string('g', 64), "sourceManifestSha256 is no checksum");
    }

    [TestCaseSource(nameof(Marks)), Parallelizable]
    public async Task ImportPackage_BadReleaseMark_Refuses(Action<Dictionary<string, object?>> alter, string reason) {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage package = Sample();
        package.AlterRelease = alter;

        await AssertRefused(instance, package, package.Write(), reason);
    }

    static void Flip(ReleasedPackage package, string file) {
        string path = Path.Combine(package.Folder, file);
        byte[] bytes = File.ReadAllBytes(path);
        bytes[bytes.Length / 2] ^= 1;
        File.WriteAllBytes(path, bytes);
    }

    static IEnumerable<TestCaseData> Files() {
        TestCaseData Case(string name, Action<ReleasedPackage> damage, string reason) =>
            new TestCaseData(damage, reason).SetName($"ImportPackage_{name}_Refuses");

        yield return Case("ReleaseByteChanged", p => Flip(p, "release.json"), "release_checksum:");
        yield return Case("ManifestByteChanged", p => Flip(p, "manifest.json"), "manifest");
        yield return Case("NodeListByteChanged", p => Flip(p, "nodes.jsonl"), "list_checksum: nodes.jsonl");
        yield return Case("LinkListByteChanged", p => Flip(p, "links.jsonl"), "list_checksum: links.jsonl");
        yield return Case("BorderListByteChanged", p => Flip(p, "border.jsonl"), "list_checksum: border.jsonl");
        yield return Case("ContentByteChanged", p => Flip(p, "content/11"), "content_checksum: 11");
        yield return Case("ContentMissing", p => File.Delete(Path.Combine(p.Folder, "content", "11")), "content_missing: 11");
        yield return Case("ContentTooMany", p => File.WriteAllText(Path.Combine(p.Folder, "content", "12"), "x"), "content_without_node: 12");
        yield return Case("ForeignFile", p => File.WriteAllText(Path.Combine(p.Folder, "notes.txt"), "x"), "package_files:");
        yield return Case("ContentIsLink", p => {
            string content = Path.Combine(p.Folder, "content", "11");
            string moved = p.Folder + ".moved";
            File.Move(content, moved);
            File.CreateSymbolicLink(content, moved);
        }, "neither links");
    }

    [TestCaseSource(nameof(Files)), Parallelizable]
    public async Task ImportPackage_DamagedFiles_Refuses(Action<ReleasedPackage> damage, string reason) {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage package = Sample();
        string release = package.Write();
        damage(package);

        await AssertRefused(instance, package, release, reason);
        File.Delete(package.Folder + ".moved");
    }

    static IEnumerable<TestCaseData> Records() {
        TestCaseData Case(string name, Action<ReleasedPackage> change, string reason) =>
            new TestCaseData(change, reason).SetName($"ImportPackage_{name}_Refuses");

        yield return Case("UnknownNodeField", p => p.Nodes[0]["extra"] = "x", "nodes.jsonl: line 1: unknown field");
        yield return Case("MissingNodeField", p => p.Nodes[1].Remove("substance"), "nodes.jsonl: line 2: field 'substance' is missing");
        yield return Case("NullNumber", p => p.Nodes[0]["ownerId"] = null, "field 'ownerId' has a value of the wrong kind");
        yield return Case("FractionForNumber", p => p.Nodes[0]["severity"] = 1.5, "field 'severity' has a value of the wrong kind");
        yield return Case("UnknownAccess", p => p.Nodes[0]["access"] = "Everything", "field 'access' has an unknown value");
        yield return Case("TimeWithZone", p => p.Nodes[0]["created"] = "2029-01-02T03:04:05Z", "field 'created' has a value of the wrong kind");
        yield return Case("TimeWithOffset", p => p.Nodes[0]["lastUpdate"] = "2029-01-02T03:04:05+02:00", "field 'lastUpdate' has a value of the wrong kind");
        yield return Case("UnknownLinkField", p => p.Links[0]["extra"] = 1L, "links.jsonl: line 1: unknown field");
        yield return Case("MissingLinkField", p => p.Links[0].Remove("context"), "field 'context' is missing");
        yield return Case("NullLinkEnd", p => p.Border[0]["sourceId"] = null, "border.jsonl: line 1: field 'sourceId'");
        yield return Case("FractionLinkEnd", p => p.Links[0]["targetId"] = 12.5, "field 'targetId' has a value of the wrong kind");
        yield return Case("UnknownLinkType", p => p.Links[0]["linkType"] = "Both", "field 'linkType' has an unknown value");
        yield return Case("IdAtFirstNewId", p => p.Node(5000), "id_range: 5000");
        yield return Case("IdTwice", p => p.Node(12), "id_twice: 12");
        yield return Case("BlankType", p => p.Nodes[0]["type"] = " ", "empty_type: 11");
        yield return Case("WrongContentLength", p => p.AlterNodes = () => p.Nodes[0]["contentLength"] = 4L, "content_length: 11");
        yield return Case("LinkEndMissing", p => p.Link(11, 77), "link_end_missing: 11-77");
        yield return Case("LinkToItself", p => p.Link(11, 11), "link_to_itself: 11-11");
        yield return Case("PairTwice", p => p.BorderLink(12, 11, 11), "link_twice: 12-11");
        yield return Case("BorderWithBothEnds", p => p.BorderLink(11, 13, 13), "border_link_ends: 11-13");
    }

    [TestCaseSource(nameof(Records)), Parallelizable]
    public async Task ImportPackage_BadRecord_Refuses(Action<ReleasedPackage> change, string reason) {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage package = Sample();
        change(package);

        await AssertRefused(instance, package, package.Write(), reason);
    }

    [Test, Parallelizable]
    public async Task ImportPackage_ManyFindings_NamesTwentyAndTheTotalWithoutNames() {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage package = new();
        for (int i = 0; i < 25; i++)
            package.Node(6000 + i, Encoding.UTF8.GetString("secret text"u8))["name"] = "secret name";

        CliResult result = await Check(instance, package, package.Write());

        Assert.That(result.StdErr, Does.Contain($"id_range: {string.Join(", ", Enumerable.Range(6000, 20))} (total 25)"));
        Assert.That(result.StdErr + result.StdOut, Does.Not.Contain("secret"));
    }

    static IEnumerable<TestCaseData> Values() {
        TestCaseData Case(string name, Action<ReleasedPackage> change, string reason) =>
            new TestCaseData(change, reason).SetName($"ImportPackage_{name}_Refuses");
        static void Write(ReleasedPackage package, string placeholder, string literal) =>
            package.AlterText = text => text.Replace(placeholder, literal);

        foreach (string field in new[] { "name", "type", "status", "refinement", "substance", "contentType" })
            yield return Case($"HalfSurrogateIn_{field}", p => { p.Nodes[0][field] = "plumHALF"; Write(p, "HALF", "\\ud800"); }, "half_surrogate: 11");
        yield return Case("LowSurrogateAlone", p => { p.Nodes[0]["name"] = "HALFplum"; Write(p, "HALF", "\\udc00"); }, "half_surrogate: 11");
        yield return Case("HalfSurrogateInLabel", p => { p.Links[0]["context"] = "HALF"; Write(p, "HALF", "\\ud800"); }, "half_surrogate: 11-12");
        yield return Case("HalfSurrogateInPart", p => { p.Part = "yardHALF"; Write(p, "HALF", "\\ud800"); }, "half_surrogate: the part name");
        foreach (string literal in new[] { "NaN", "Infinity", "-0.0" })
            yield return Case($"Position_{literal}", p => { p.Nodes[0]["y"] = "ODD"; Write(p, "\"ODD\"", literal); }, "position: 11");
        foreach (string count in new[] { "nodes", "contents", "links", "borderLinks" })
            yield return Case($"ManifestCounts_{count}Wrong", p => p.AlterManifest = m => ((Dictionary<string, object?>)m["counts"]!)[count] = 9L, $"count_differs: {count}");
    }

    [TestCaseSource(nameof(Values)), Parallelizable]
    public async Task ImportPackage_ValueTheDatabaseWouldChange_Refuses(Action<ReleasedPackage> change, string reason) {
        using ImportInstance instance = await Prepared();
        using ReleasedPackage package = Sample();
        change(package);

        await AssertRefused(instance, package, package.Write(), reason);
    }

    [Test, Parallelizable]
    public void ReadContent_ContentChangedAfterTheCheck_Refuses() {
        using ReleasedPackage released = Sample();
        ImportPackage package = new PackageReader().Read(released.Folder, released.Write(), 5000, false);
        File.WriteAllText(Path.Combine(released.Folder, "content", "11"), "other");

        Assert.That(() => package.ReadContent(package.Nodes[0]), Throws.ArgumentException.With.Message.Contains("content_checksum:"));
    }
}
