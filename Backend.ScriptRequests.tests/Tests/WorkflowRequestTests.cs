using System.Net;
using System.Text;
using Backend.Models.ScriptRequests;
using Backend.Services.ScriptRequests;
using Backend.tests.Fixtures;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Which workflow changes are taken and what a read shows of them.</summary>
[TestFixture, Parallelizable]
public sealed class WorkflowRequestTests {
    const string Path = ".github/workflows/ci.yml";

    static ScriptFile File(string path = Path, string? oldText = "a\n", string? newText = "b\n") =>
        new() { Path = path, OldText = oldText, NewText = newText };

    static async Task<ScriptRequestFixture> HostAsync(GitHubStandIn github, bool onPostgres = false) {
        ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(onPostgres, github: github);
        fixture.UseShipped("workflow");
        return fixture;
    }

    static async Task<ScriptRequestDetails> CreatedAsync(ScriptRequestFixture fixture, params ScriptFile[] files) {
        (HttpStatusCode status, string body) = await fixture.WorkflowAsync("dev", files);
        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        return Json.Read<ScriptRequestDetails>(body);
    }

    static async Task RefusedAsync(ScriptRequestFixture fixture, string expected, params ScriptFile[] files) {
        (HttpStatusCode status, string body) = await fixture.WorkflowAsync("dev", files);

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
        Assert.That(body, Does.Contain(expected));
        Assert.That(await fixture.Database.Load<ScriptRequest>().ExecuteEntitiesAsync().ToArrayAsync(), Is.Empty);
    }

    static string Rebuilt(ScriptFileDifference file, ScriptLineKind without) => string.Concat(file.Lines
        .Where(line => line.Kind != without)
        .Select(line => line.NoNewline ? line.Text : line.Text + "\n"));

    [TestCase(".github/ci.yml"), Parallelizable, Category("Unit")]
    [TestCase(".github/workflows/sub/ci.yml")]
    [TestCase(".github/workflows/../ci.yml")]
    [TestCase(".github/workflows/..yml")]
    [TestCase(".github/workflows/ci.sh")]
    [TestCase(".github/workflows/ci.yml\n")]
    [TestCase(".github/workflows/c i.yml")]
    [TestCase(".GitHub/workflows/ci.yml")]
    [TestCase("/.github/workflows/ci.yml")]
    [TestCase("src/.github/workflows/ci.yml")]
    [TestCase("")]
    [TestCase(null)]
    public async Task CreateAsync_PathOutsideTheWorkflowFolder_IsRefused(string? path) {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await HostAsync(github);

        await RefusedAsync(fixture, "directly in .github/workflows/", File(path!));
    }

    [TestCase("main"), Parallelizable, Category("Unit")]
    [TestCase("master")]
    [TestCase("Dev")]
    [TestCase("refs/heads/dev")]
    [TestCase("dev:refs/heads/main")]
    [TestCase("workflow/")]
    [TestCase("workflow/a/b")]
    [TestCase("workflow/a..b")]
    [TestCase("workflow/a.lock")]
    [TestCase("feature/x")]
    public async Task CreateAsync_TargetOtherThanDevOrAWorkflowBranch_IsRefused(string target) {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await HostAsync(github);

        (HttpStatusCode status, string body) = await fixture.WorkflowAsync(target, File());

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
        Assert.That(body, Does.Contain("Value of parameter 'target' is not allowed"));
    }

    [TestCase("dev"), Parallelizable, Category("Unit")]
    [TestCase("workflow/remove-secrets_2")]
    public async Task CreateAsync_AllowedTarget_IsTakenWithoutReachingGitHub(string target) {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await HostAsync(github);

        (HttpStatusCode status, string body) = await fixture.WorkflowAsync(target, File());

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        ScriptRequestDetails request = Json.Read<ScriptRequestDetails>(body);
        Assert.That(request.State, Is.EqualTo(ScriptRequestState.Waiting));
        Assert.That(request.Parameters, Is.EquivalentTo(new Dictionary<string, string> { ["repository"] = "owner/name", ["target"] = target }));
        Assert.That(request.Shipped, Is.True);
        Assert.That(github.Grants, Is.Empty);
    }

    [TestCase(0), Parallelizable, Category("Unit")]
    [TestCase(6)]
    public async Task CreateAsync_NoneOrMoreThanFiveFiles_IsRefused(int count) {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await HostAsync(github);

        await RefusedAsync(fixture, "takes 1 to 5 files",
            Enumerable.Range(0, count).Select(index => File($".github/workflows/{index}.yml")).ToArray());
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_FiveFiles_IsTaken() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await HostAsync(github);

        ScriptRequestDetails request = await CreatedAsync(fixture,
            Enumerable.Range(0, 5).Select(index => File($".github/workflows/{index}.yaml")).ToArray());

        Assert.That(request.Files, Has.Length.EqualTo(5));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_NullInPlaceOfAFile_IsRefused() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await HostAsync(github);

        await RefusedAsync(fixture, "takes 1 to 5 files", File(), null!);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_PathNamedTwice_IsRefused() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await HostAsync(github);

        await RefusedAsync(fixture, "is named twice", File(), File(newText: "c\n"));
    }

    [TestCase(null, "b\n", "needs both texts"), Parallelizable, Category("Unit")]
    [TestCase("a\n", null, "needs both texts")]
    [TestCase("a\n", "a\n", "is not changed")]
    [TestCase("", "", "is not changed")]
    [TestCase("a\n", "a\0b", "control character")]
    [TestCase("a\u001bb", "b\n", "control character")]
    [TestCase("a\n", "a\u0085b", "control character")]
    public async Task CreateAsync_TextsWhichCanNotBeAChange_IsRefused(string? oldText, string? newText, string expected) {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await HostAsync(github);

        await RefusedAsync(fixture, expected, File(oldText: oldText, newText: newText));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_HalfASurrogatePair_IsRefused() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await HostAsync(github);
        string body = Json.WriteString(new ScriptRequestParameters {
            Script = "workflow", Reason = "build", Files = [File(newText: "MARK")],
            Parameters = new() { ["repository"] = "owner/name", ["target"] = "dev" }
        }).Replace("MARK", "\\ud800");

        (HttpStatusCode status, string answer) = await fixture.SendAsync(HttpMethod.Post, ScriptRequestFixture.Url(), fixture.AgentKey, body);

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), answer);
        Assert.That(await fixture.Database.Load<ScriptRequest>().ExecuteEntitiesAsync().ToArrayAsync(), Is.Empty);
    }

    [TestCase(false, HttpStatusCode.OK), Parallelizable, Category("Unit")]
    [TestCase(true, HttpStatusCode.BadRequest)]
    public async Task CreateAsync_TextAtAndAboveSixtyKilobytes_IsTakenAndRefused(bool above, HttpStatusCode expected) {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await HostAsync(github);
        string text = new string('\u00e4', 30 * 1024) + (above ? "a" : "");
        Assert.That(Encoding.UTF8.GetByteCount(text), Is.EqualTo(60 * 1024 + (above ? 1 : 0)));

        (HttpStatusCode status, string body) = await fixture.WorkflowAsync("dev", File(newText: text));

        Assert.That(status, Is.EqualTo(expected), body);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_FilesForAScriptWhichTakesNone_IsRefused() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await HostAsync(github);

        (HttpStatusCode status, string body) = await fixture.SendAsync(HttpMethod.Post, ScriptRequestFixture.Url(), fixture.AgentKey,
            Json.WriteString(new ScriptRequestParameters {
                Script = "promote", Reason = "release", Files = [File()],
                Parameters = new() { ["repository"] = "owner/name", ["commit"] = ScriptRequestFixture.Commit, ["target"] = "master" }
            }));

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
        Assert.That(body, Does.Contain("takes no files"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_FilesBesideAnAccess_IsRefused() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await HostAsync(github);

        (HttpStatusCode status, string body) = await fixture.SendAsync(HttpMethod.Post, ScriptRequestFixture.Url(), fixture.AgentKey,
            Json.WriteString(new ScriptRequestParameters { Access = "api", Reason = "read", Files = [File()] }));

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
        Assert.That(body, Does.Contain("not both"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_FilesNamedAsAParameterValue_IsRefused() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await HostAsync(github);

        (HttpStatusCode status, string body) = await fixture.SendAsync(HttpMethod.Post, ScriptRequestFixture.Url(), fixture.AgentKey,
            Json.WriteString(new ScriptRequestParameters {
                Script = "workflow", Reason = "build", Files = [File()],
                Parameters = new() { ["repository"] = "owner/name", ["target"] = "dev", ["files"] = "x" }
            }));

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
        Assert.That(body, Does.Contain("Unknown parameter 'files'"));
    }

    [TestCase(false), Parallelizable, Category("Unit")]
    [TestCase(true)]
    public async Task GetAsync_WorkflowChange_ShowsADifferenceWhichRebuildsBothTextsExactly(bool postgres) {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await HostAsync(github, postgres);
        ScriptFile[] files = [
            File(oldText: "\uFEFFon: push\r\njobs:\n\ta: \"\u202E\u200B\u2028\"\n\n\nlast", newText: "\uFEFFon: push\njobs:\n\ta: \"\u2705 \ud83d\ude80 \\ </script>\"\n\n\nlast\n"),
            File(".github/workflows/new.yml", "", "x\n"),
            File(".github/workflows/gone.yml", "y", "")
        ];

        ScriptRequestDetails created = await CreatedAsync(fixture, files);
        ScriptRequestDetails read = await fixture.ReadAsync(created.Id);

        Assert.That(read.Files!.Select(file => (file.Path, file.Change)), Is.EqualTo(new[] {
            (Path, ScriptFileChange.Changed),
            (".github/workflows/new.yml", ScriptFileChange.Added),
            (".github/workflows/gone.yml", ScriptFileChange.Deleted)
        }));
        Assert.That(read.Files!.Select(file => Rebuilt(file, ScriptLineKind.Added)), Is.EqualTo(files.Select(file => file.OldText)).AsCollection);
        Assert.That(read.Files!.Select(file => Rebuilt(file, ScriptLineKind.Removed)), Is.EqualTo(files.Select(file => file.NewText)).AsCollection);
    }

    [TestCase("a\nb", "a\nb\n"), Parallelizable, Category("Unit")]
    [TestCase("a\nb\n", "a\nb")]
    public async Task GetAsync_OnlyTheFinalNewlineChanging_ShowsTheLastLineAsChanged(string oldText, string newText) {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await HostAsync(github);

        ScriptRequestDetails request = await CreatedAsync(fixture, File(oldText: oldText, newText: newText));

        Assert.That(request.Files!.Single().Lines.Select(line => (line.Kind, line.Text, line.NoNewline)), Is.EqualTo(new[] {
            (ScriptLineKind.Same, "a", false),
            (ScriptLineKind.Removed, "b", !oldText.EndsWith('\n')),
            (ScriptLineKind.Added, "b", !newText.EndsWith('\n'))
        }));
    }

    [Test, Parallelizable, Category("Unit")]
    public void Of_LinesChangedAndMoved_KeepsEveryLineWhichStays() {
        ScriptFileDifference difference = ScriptDifference.Of(File(oldText: "a\nb\nc\nd\ne\n", newText: "a\nc\nd\nx\ne\n"));

        Assert.That(difference.Lines.Select(line => $"{line.Kind} {line.Text}"),
            Is.EqualTo(new[] { "Same a", "Removed b", "Same c", "Same d", "Added x", "Same e" }));
    }

    [TestCase("  a\nb\nc\n", " a\nb\nc\n", "-  a|+ a| b| c"), Parallelizable, Category("Unit")]
    [TestCase("a\n  b\nc\n", "a\n b\nc\n", " a|-  b|+ b| c")]
    [TestCase("a\nb\n    if: x\n", "a\nb\n  if: x\n", " a| b|-    if: x|+  if: x")]
    [TestCase("a\nb\nc\n", "A\nb\nc\n", "-a|+A| b| c")]
    [TestCase("a\nb\nc\n", "a\nB\nc\n", " a|-b|+B| c")]
    [TestCase("a\nb\nc\n", "a\nb\nC\n", " a| b|-c|+C")]
    [TestCase("a \nb\n", "a\nb\n", "-a |+a| b")]
    [TestCase("a\n\tb\n", "a\n b\n", " a|-\tb|+ b")]
    [TestCase("1\n  m\n2\n", "one\n m\ntwo\n", "-1|-  m|-2|+one|+ m|+two")]
    [TestCase("1\nm\n2\n", "one\nM\ntwo\n", "-1|-m|-2|+one|+M|+two")]
    [TestCase("a\n\n\nb\n", "a\n\nb\n", " a| |-| b")]
    [TestCase("a\n\nb\n", "a\n\n\nb\n", " a| |+| b")]
    [TestCase("a\na\nb\n", "a\nb\n", " a|-a| b")]
    [TestCase("a\nb\n", "a\na\nb\n", " a|+a| b")]
    [TestCase("a\nb\nb\nc\n", "a\nb\nc\n", " a| b|-b| c")]
    [TestCase("a\nb\nb\n", "a\nb\n", " a| b|-b")]
    [TestCase("a\nb\n", "a\nb\nb\n", " a| b|+b")]
    [TestCase("x\nx\n", "x\n", " x|-x")]
    [TestCase("x\n", "x\nx\n", " x|+x")]
    public void Of_SmallOrRepeatedChange_ShowsExactlyThatLineAsChanged(string oldText, string newText, string shown) {
        ScriptFileDifference difference = ScriptDifference.Of(File(oldText: oldText, newText: newText));

        Assert.That(string.Join('|', difference.Lines.Select(line => $"{" +-"[(int)line.Kind]}{line.Text}")), Is.EqualTo(shown));
    }

    [TestCase(1500, "\n", HttpStatusCode.OK), Parallelizable, Category("Unit")]
    [TestCase(1501, "\n", HttpStatusCode.BadRequest)]
    [TestCase(1500, "", HttpStatusCode.OK)]
    [TestCase(1501, "", HttpStatusCode.BadRequest)]
    public async Task CreateAsync_TextAtAndAboveTheMostLines_IsTakenAndRefused(int lines, string end, HttpStatusCode expected) {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await HostAsync(github);
        string text = string.Join('\n', Enumerable.Repeat("x", lines)) + end;

        (HttpStatusCode newStatus, string newBody) = await fixture.WorkflowAsync("dev", File(newText: text));
        (HttpStatusCode oldStatus, string oldBody) = await fixture.WorkflowAsync("dev", File(oldText: text));

        Assert.That(newStatus, Is.EqualTo(expected), newBody);
        Assert.That(oldStatus, Is.EqualTo(expected), oldBody);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_WorkflowChangeWithoutOrWithOtherChecksum_ConflictsAndStartsNothing() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await HostAsync(github);
        ScriptRequestDetails request = await CreatedAsync(fixture, File());
        ScriptRequestDetails other = await CreatedAsync(fixture, File(newText: "c\n"));
        Assert.That(request.Checksum, Does.Match("^[0-9a-f]{64}$").And.Not.EqualTo(other.Checksum));

        foreach (string? checksum in new[] { null, "", other.Checksum }) {
            (HttpStatusCode status, string body) = await fixture.ApproveAsync(request.Id, fixture.Token(fixture.ReleaserId), checksum);

            Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body);
            Assert.That(body, Does.Contain("script_request_checksum"));
        }

        Assert.That((await fixture.RowAsync(request.Id)).State, Is.EqualTo(ScriptRequestState.Waiting));
        Assert.That(github.Grants, Is.Empty);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_FilesChangedSinceTheRead_Conflicts() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await HostAsync(github);
        ScriptRequestDetails request = await CreatedAsync(fixture, File());
        string files = Json.WriteString(new[] { File(newText: "other\n") });
        await fixture.Database.Update<ScriptRequest>().Set(row => row.Files == files).Where(row => row.Id == request.Id).ExecuteAsync();

        (HttpStatusCode status, string body) = await fixture.ApproveAsync(request.Id, fixture.Token(fixture.ReleaserId), request.Checksum);

        Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body);
        Assert.That(body, Does.Contain("script_request_checksum"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task GetAsync_Promote_CarriesNoChecksum() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await HostAsync(github);
        ScriptRequestDetails created = await fixture.RequestAsync();

        ScriptRequestDetails read = await fixture.ReadAsync(created.Id);

        Assert.That(read.Checksum, Is.Null);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task List_WorkflowChange_LeavesTheDifferenceOut() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await HostAsync(github);
        await CreatedAsync(fixture, File());

        (HttpStatusCode status, string body) = await fixture.SendAsync(HttpMethod.Get, ScriptRequestFixture.Url(), fixture.Token(fixture.ReleaserId));

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That(body, Does.Contain("\"script\":\"workflow\"").And.Not.Contain("\"lines\""));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task GetAsync_AnotherUsersWorkflowChange_ShowsNoFiles() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await HostAsync(github);
        ScriptRequestDetails created = await CreatedAsync(fixture, File(newText: "hidden\n"));
        string key = await fixture.AddKeyAsync(await fixture.AddUserAsync("other", "read"), "read");

        (HttpStatusCode status, string body) = await fixture.SendAsync(HttpMethod.Get, ScriptRequestFixture.Url(created.Id.ToString()), key);

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That(Json.Read<ScriptRequestDetails>(body).Id, Is.EqualTo(created.Id));
        Assert.That(body, Does.Not.Contain("hidden").And.Not.Contain("ci.yml"));
    }
}
