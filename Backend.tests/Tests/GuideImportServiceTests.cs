#nullable enable
using System.Text;
using Backend.Models;
using Backend.Models.Nodes;
using Backend.Services.Embeddings;
using Backend.tests.Fixtures;
using Microsoft.Extensions.Logging;
using Pooshit.Ocelot.Entities;

namespace Backend.tests.Tests;

/// <summary>
/// checks what an import of the guides does to a database, on the first run and on later ones
/// </summary>
[TestFixture, Parallelizable]
public class GuideImportServiceTests {
    const string GettingStarted = "DiVoid guide: Getting started";
    const string Tasks = "DiVoid guide: Tasks";

    static async Task<Node> Single(GuideEnvironment environment, string name) {
        Node[] nodes = await environment.NodesNamed(name);
        Assert.That(nodes, Has.Length.EqualTo(1), name);
        return nodes[0];
    }

    static string Text(Node node) => Encoding.UTF8.GetString(node.Content);

    static string Shipped(string file) => File.ReadAllText(Path.Combine(GuideEnvironment.ShippedDirectory, file));

    static Task Edit(GuideEnvironment environment, long nodeId, string text)
        => environment.Nodes.UploadContent(nodeId, "text/markdown", new MemoryStream(Encoding.UTF8.GetBytes(text)), 0, true);

    static Task<long[]> Neighbours(GuideEnvironment environment, long nodeId) => environment.Database.Load<NodeLink>()
        .Where(l => l.SourceId == nodeId || l.TargetId == nodeId).ExecuteEntitiesAsync()
        .Select(l => l.SourceId == nodeId ? l.TargetId : l.SourceId).ToArrayAsync().AsTask();

    [Test, Parallelizable]
    public async Task RunAsync_FreshDatabase_CreatesSevenGuidesWithTypeTextAndRecord() {
        using GuideEnvironment environment = new();

        await environment.Import();

        Node[] nodes = await environment.AllNodes();
        long documentation = await environment.Database.Load<NodeType>(t => t.Id).Where(t => t.Type == "documentation").ExecuteScalarAsync<long>();
        Node tasks = await Single(environment, Tasks);
        Assert.Multiple(async () => {
            Assert.That(nodes.Select(n => n.Name), Is.EquivalentTo(new[] {
                GettingStarted, "DiVoid guide: Search and file", Tasks, "DiVoid guide: Documentation and obsolescence",
                "DiVoid guide: Messages", "DiVoid guide: MCP tools", "DiVoid guide: Meeting transcripts"
            }));
            Assert.That(nodes.Select(n => n.TypeId), Is.All.EqualTo(documentation));
            Assert.That(Text(tasks), Is.EqualTo(Shipped("tasks.md")));
            Assert.That(tasks.ContentType, Is.EqualTo("text/markdown; charset=utf-8"));
            Assert.That(await environment.Record(), Is.Not.Null);
            Assert.That(environment.Log.Messages, Has.Exactly(7).StartsWith("event=guides.created"));
        });
    }

    [Test, Parallelizable]
    public async Task RunAsync_FreshDatabase_LinksGuidesToAnOnboardingNodeOnlyAdminsWrite() {
        using GuideEnvironment environment = new();

        await environment.Import();

        Node start = await Single(environment, GettingStarted);
        Node tasks = await Single(environment, Tasks);
        long[] others = (await environment.AllNodes()).Where(n => n.Id != start.Id).Select(n => n.Id).ToArray();
        Assert.Multiple(async () => {
            Assert.That(start.Access, Is.EqualTo(NodeAccess.Read));
            Assert.That(tasks.Access, Is.EqualTo(NodeAccess.Read | NodeAccess.Write));
            Assert.That(await Neighbours(environment, start.Id), Is.EquivalentTo(others));
            Assert.That(Encoding.UTF8.GetString(await environment.Onboarding.GetPage()), Is.EqualTo(Shipped("getting-started.md")));
        });
    }

    [Test, Parallelizable]
    public async Task RunAsync_SameVersionAgain_ChangesNothing() {
        using GuideEnvironment environment = new();
        await environment.Import();
        Node[] first = await environment.AllNodes();
        string record = (await environment.Record()).Value;

        await environment.Import();

        Node[] second = await environment.AllNodes();
        Assert.Multiple(async () => {
            Assert.That(second.Select(n => (n.Id, n.LastUpdate)), Is.EquivalentTo(first.Select(n => (n.Id, n.LastUpdate))));
            Assert.That((await environment.Record()).Value, Is.EqualTo(record));
        });
    }

    [Test, Parallelizable]
    public async Task RunAsync_UnchangedGuide_IsUpdated() {
        using GuideEnvironment environment = new();
        await environment.Import();
        long nodeId = (await Single(environment, Tasks)).Id;

        environment.Write("tasks.md", "second version");
        await environment.Import();
        Node second = await Single(environment, Tasks);
        environment.Write("tasks.md", "third version");
        await environment.Import();

        Node third = await Single(environment, Tasks);
        Assert.Multiple(() => {
            Assert.That(Text(second), Is.EqualTo("second version"));
            Assert.That(Text(third), Is.EqualTo("third version"));
            Assert.That(third.Id, Is.EqualTo(nodeId));
        });
    }

    [Test, Parallelizable]
    public async Task RunAsync_ChangedGuide_IsLeftAlone() {
        using GuideEnvironment environment = new();
        await environment.Import();
        await Edit(environment, (await Single(environment, Tasks)).Id, "our own rules");
        environment.Write("tasks.md", "second version");

        await environment.Import();
        await environment.Import();

        int[] warnings = Enumerable.Range(0, environment.Log.Messages.Length)
            .Where(i => environment.Log.Levels[i] == LogLevel.Warning).ToArray();
        Assert.Multiple(async () => {
            Assert.That(Text(await Single(environment, Tasks)), Is.EqualTo("our own rules"));
            Assert.That(warnings, Has.Length.EqualTo(2));
            Assert.That(environment.Log.Messages[warnings[0]], Does.Contain("reason=changed_by_instance newerVersion=tasks.md"));
        });
    }

    [Test, Parallelizable]
    public async Task RunAsync_DeletedGuide_StaysDeleted() {
        using GuideEnvironment environment = new();
        await environment.Import();
        await environment.Nodes.Delete((await Single(environment, Tasks)).Id, 0, true);
        environment.Write("tasks.md", "second version");

        await environment.Import();

        Assert.Multiple(async () => {
            Assert.That(environment.Log.Messages, Has.Some.Contains("key=tasks").And.Some.Contains("reason=deleted"));
            Assert.That(await environment.NodesNamed(Tasks), Is.Empty);
            Assert.That(await environment.AllNodes(), Has.Length.EqualTo(6));
        });
    }

    [Test, Parallelizable]
    public async Task RunAsync_DeletedOnboardingGuide_AddsNewGuideWithoutLink() {
        using GuideEnvironment environment = new();
        await environment.Import();
        await environment.Nodes.Delete((await Single(environment, GettingStarted)).Id, 0, true);
        environment.Write("extra.md", "an added guide");
        environment.Write("manifest.json", """
            [
              {"key": "getting-started", "name": "DiVoid guide: Getting started", "type": "documentation", "file": "getting-started.md", "onboarding": true},
              {"key": "extra", "name": "Added guide", "type": "documentation", "file": "extra.md"}
            ]
            """);

        await environment.Import();

        Node added = await Single(environment, "Added guide");
        Assert.Multiple(async () => {
            Assert.That(await environment.NodesNamed(GettingStarted), Is.Empty);
            Assert.That(await Neighbours(environment, added.Id), Is.Empty);
        });
    }

    [Test, Parallelizable]
    public async Task RunAsync_PageAlreadyChosen_KeepsTheChoice() {
        using GuideEnvironment environment = new();
        long own = (await environment.Nodes.CreateNode(new NodeDetails { Type = "documentation", Name = "our page", Access = NodeAccess.Read }, 0, true)).Id!.Value;
        await Edit(environment, own, "our welcome");
        await environment.Onboarding.SetPageNode(own);

        await environment.Import();

        Assert.That(await environment.NodesNamed(GettingStarted), Has.Length.EqualTo(1));
        Assert.That(Encoding.UTF8.GetString(await environment.Onboarding.GetPage()), Is.EqualTo("our welcome"));
    }

    [Test, Parallelizable]
    public async Task RunAsync_ContentWriteFails_LeavesNeitherNodeNorRecord() {
        using GuideEnvironment environment = new();

        Assert.That(async () => await environment.Import(new ThrowingContentObserver()), Throws.InvalidOperationException.With.Message.Contains("rejected the content"));

        Assert.That(await environment.AllNodes(), Is.Empty);
        Assert.That(await environment.Record(), Is.Null);
        Assert.That(environment.Log.Messages, Has.None.StartsWith("event=guides.created"));
    }

    [Test, Parallelizable]
    public async Task RunAsync_DeletedOnboardingGuideWithoutChosenPage_ChoosesNone() {
        using GuideEnvironment environment = new();
        await environment.Import();
        await environment.Nodes.Delete((await Single(environment, GettingStarted)).Id, 0, true);
        await environment.Database.Delete<Metadata>().Where(m => m.Name == MetadataKeys.OnboardingNode).ExecuteAsync();

        await environment.Import();

        Assert.That(await environment.Database.Load<Metadata>().Where(m => m.Name == MetadataKeys.OnboardingNode).ExecuteEntityAsync(), Is.Null);
    }

    [Test, Parallelizable]
    public async Task RunAsync_VectorsOfAnotherModel_IsRefusedBeforeWriting() {
        using GuideEnvironment environment = new();
        await environment.Database.Insert<Metadata>().Columns(m => m.Name, m => m.Value)
            .Values(MetadataKeys.EmbeddingModel, "another-model").ExecuteAsync();

        Assert.That(async () => await environment.Import(new EmbeddingCapability(true, new HashedWordEmbeddingProducer())),
            Throws.InvalidOperationException.With.Message.Contains("embedding model mismatch"));

        Assert.That(await environment.AllNodes(), Is.Empty);
    }

    [TestCase("[]")]
    [TestCase("""[{"key":"a","name":"a","type":"documentation","file":"tasks.md","onboarding":true},{"key":"b","name":"b","type":"documentation","file":"mcp-tools.md","onboarding":true}]""")]
    [Parallelizable]
    public async Task RunAsync_NotExactlyOneOnboardingGuide_IsRefusedBeforeWriting(string manifest) {
        using GuideEnvironment environment = new();
        environment.Write("manifest.json", manifest);

        Assert.That(async () => await environment.Import(), Throws.ArgumentException.With.Message.Contains("exactly one guide as onboarding"));

        Assert.That(await environment.AllNodes(), Is.Empty);
    }

    [Test, Parallelizable]
    public async Task RunAsync_GuideFileMissing_WritesNothing() {
        using GuideEnvironment environment = new();
        environment.Write("manifest.json", """
            [
              {"key": "getting-started", "name": "DiVoid guide: Getting started", "type": "documentation", "file": "getting-started.md", "onboarding": true},
              {"key": "absent", "name": "Absent", "type": "documentation", "file": "absent.md"}
            ]
            """);

        Assert.That(async () => await environment.Import(), Throws.InstanceOf<FileNotFoundException>());

        Assert.That(await environment.AllNodes(), Is.Empty);
    }
}
