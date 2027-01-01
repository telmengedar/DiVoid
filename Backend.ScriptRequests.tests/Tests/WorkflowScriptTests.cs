using System.Net;
using Backend.Models.ScriptRequests;
using Backend.Services.ScriptRequests;
using Backend.tests.Fixtures;
using Pooshit.Json;
using static Backend.tests.Fixtures.WorkflowRepository;

namespace Backend.tests.Tests;

/// <summary>A Yes to the shipped workflow script, run as the script user against a repository served over HTTP.</summary>
[TestFixture, NonParallelizable]
[Description("Runs share the script user; only a root process on Linux can start them.")]
public sealed class WorkflowScriptTests {
    const string New = ".github/workflows/new.yml";

    [SetUp]
    public void RequireRoot() {
        if (!OperatingSystem.IsLinux() || !Environment.IsPrivilegedProcess)
            Assert.Ignore("Switching the user needs a root process on Linux.");
    }

    static ScriptFile File(string path, string oldText, string newText) => new() { Path = path, OldText = oldText, NewText = newText };

    static async Task<ScriptRequestFixture> HostAsync(GitHubStandIn github) {
        github.Workflows = "write";
        ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(github: github, processes: new ProcessScriptRunner(new ScriptLimits()));
        fixture.UseShipped("workflow");
        return fixture;
    }

    static async Task<ScriptRequest> RunAsync(ScriptRequestFixture fixture, string target, params ScriptFile[] files) {
        (HttpStatusCode created, string body) = await fixture.WorkflowAsync(target, files);
        Assert.That(created, Is.EqualTo(HttpStatusCode.OK), body);
        ScriptRequestDetails request = Json.Read<ScriptRequestDetails>(body);
        long id = request.Id;
        (HttpStatusCode approved, string answer) = await fixture.ApproveAsync(id, fixture.Token(fixture.ReleaserId), request.Checksum);
        Assert.That(approved, Is.EqualTo(HttpStatusCode.OK), answer);

        ScriptRequest row = await fixture.RowAsync(id);
        for (int attempt = 0; attempt < 1500 && row.State == ScriptRequestState.Running; attempt++) {
            await Task.Delay(20);
            row = await fixture.RowAsync(id);
        }

        return row;
    }

    [Test, Category("Unit")]
    public async Task ApproveAsync_WorkflowChangeOnDev_CommitsOnlyTheNamedFilesOnTopOfDev() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        WorkflowRepository repository = WorkflowRepository.Create(github.Root);
        string dev = repository.Head("dev");
        string master = repository.Head("master");
        using ScriptRequestFixture fixture = await HostAsync(github);

        ScriptRequest row = await RunAsync(fixture, "dev", File(Ci, CiText, "on: [push]\n"));

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded), row.Output);
        Assert.That(repository.Parent("dev"), Is.EqualTo(dev));
        Assert.That(repository.Changes("dev"), Is.EqualTo(new[] { $"M 100644 {Ci}" }));
        Assert.That(repository.Read("dev", Ci), Is.EqualTo("on: [push]\n"));
        Assert.That(repository.Head("master"), Is.EqualTo(master));
        Assert.That(repository.Commit("dev"), Is.EqualTo($"DiVoid <divoid@invalid>\nChange workflow files\n\n- {Ci}\n\n"));
        Assert.That(row.Output, Does.Contain($"Changed {Ci}").And.Contain($"Done: dev is at {repository.Head("dev")}."));
        Assert.That(row.Output, Does.Not.Contain(github.Issued.Single()));
        Assert.That(github.Live, Is.Empty);
    }

    [Test, Category("Unit")]
    public async Task ApproveAsync_NewAndDeletedFiles_AddsAndRemovesThem() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        WorkflowRepository repository = WorkflowRepository.Create(github.Root);
        using ScriptRequestFixture fixture = await HostAsync(github);

        ScriptRequest row = await RunAsync(fixture, "dev", File(New, "", "on: fork\n"), File(Old, OldText, ""));

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded), row.Output);
        Assert.That(repository.Changes("dev"), Is.EquivalentTo(new[] { $"A 100644 {New}", $"D 000000 {Old}" }));
        Assert.That(repository.Read("dev", New), Is.EqualTo("on: fork\n"));
        Assert.That(row.Output, Does.Contain($"Added {New}").And.Contain($"Deleted {Old}"));
    }

    [Test, Category("Unit")]
    public async Task ApproveAsync_EveryWorkflowDeletedAndThenOneAddedAgain_RemovesAndCreatesTheFolder() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        WorkflowRepository repository = WorkflowRepository.Create(github.Root);
        using ScriptRequestFixture fixture = await HostAsync(github);

        ScriptRequest deleted = await RunAsync(fixture, "dev", File(Ci, CiText, ""), File(Old, OldText, ""));
        string[] removal = repository.Changes("dev");
        ScriptRequest added = await RunAsync(fixture, "dev", File(New, "", "on: fork\n"));

        Assert.That(deleted.State, Is.EqualTo(ScriptRequestState.Succeeded), deleted.Output);
        Assert.That(removal, Is.EquivalentTo(new[] { $"D 000000 {Ci}", $"D 000000 {Old}" }));
        Assert.That(added.State, Is.EqualTo(ScriptRequestState.Succeeded), added.Output);
        Assert.That(repository.Changes("dev"), Is.EqualTo(new[] { $"A 100644 {New}" }));
        Assert.That(repository.Read("dev", ".github/dependabot.yml"), Is.EqualTo("version: 2\n"));
    }

    [TestCase("a\r\nb\r\nlast"), Category("Unit")]
    [TestCase("\uFEFF\u2705 \ud83d\ude80 $(id) `id` %s \\0 '\"\n\n\n")]
    [TestCase("x")]
    public async Task ApproveAsync_TextOfAnyForm_IsWrittenByteForByte(string text) {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        WorkflowRepository repository = WorkflowRepository.Create(github.Root);
        using ScriptRequestFixture fixture = await HostAsync(github);

        ScriptRequest first = await RunAsync(fixture, "dev", File(New, "", text));
        string written = repository.Read("dev", New);
        ScriptRequest second = await RunAsync(fixture, "dev", File(New, text, text + "!"));

        Assert.That(first.State, Is.EqualTo(ScriptRequestState.Succeeded), first.Output);
        Assert.That(written, Is.EqualTo(text));
        Assert.That(second.State, Is.EqualTo(ScriptRequestState.Succeeded), second.Output);
        Assert.That(repository.Read("dev", New), Is.EqualTo(text + "!"));
    }

    [TestCase("on: push\njobs: {}", "is not the old text"), Category("Unit")]
    [TestCase("on: push\r\njobs: {}\r\n", "is not the old text")]
    [TestCase("on: push\njobs: {} \n", "is not the old text")]
    public async Task ApproveAsync_OldTextDifferingFromTheFile_WritesNothing(string claimed, string expected) {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        WorkflowRepository repository = WorkflowRepository.Create(github.Root);
        string dev = repository.Head("dev");
        using ScriptRequestFixture fixture = await HostAsync(github);

        ScriptRequest row = await RunAsync(fixture, "dev", File(Old, OldText, "on: fork\n"), File(Ci, claimed, "on: fork\n"));

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Does.Contain(expected).And.Contain("nothing was written"));
        Assert.That(repository.Head("dev"), Is.EqualTo(dev));
        Assert.That(github.Pushes, Is.EqualTo(0));
    }

    [TestCase(Ci, "", "already exists"), Category("Unit")]
    [TestCase(New, "on: push\n", "is not a file")]
    public async Task ApproveAsync_FileThereOrMissingAgainstTheRequest_WritesNothing(string path, string oldText, string expected) {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        WorkflowRepository repository = WorkflowRepository.Create(github.Root);
        string dev = repository.Head("dev");
        using ScriptRequestFixture fixture = await HostAsync(github);

        ScriptRequest row = await RunAsync(fixture, "dev", File(path, oldText, "on: fork\n"));

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Does.Contain(expected));
        Assert.That(repository.Head("dev"), Is.EqualTo(dev));
    }

    [TestCase(Ci, "is not a file"), Category("Unit")]
    [TestCase(".github/workflows", "workflows is not a folder")]
    [TestCase(".github", ".github is not a folder")]
    public async Task ApproveAsync_LinkInThePath_WritesNothing(string link, string expected) {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        WorkflowRepository repository = WorkflowRepository.Create(github.Root);
        repository.Link("dev", link, "src");
        string dev = repository.Head("dev");
        using ScriptRequestFixture fixture = await HostAsync(github);

        ScriptRequest row = await RunAsync(fixture, "dev", File(Ci, CiText, "on: fork\n"));

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Does.Contain(expected));
        Assert.That(repository.Head("dev"), Is.EqualTo(dev));
    }

    [TestCase(true, "dev"), Category("Unit")]
    [TestCase(false, "master")]
    public async Task ApproveAsync_NewWorkflowBranch_StartsFromDevOrTheDefaultBranch(bool dev, string start) {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        WorkflowRepository repository = WorkflowRepository.Create(github.Root, dev);
        string from = repository.Head(start);
        using ScriptRequestFixture fixture = await HostAsync(github);

        ScriptRequest row = await RunAsync(fixture, "workflow/next", File(Ci, CiText, "on: fork\n"));

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded), row.Output);
        Assert.That(repository.Parent("workflow/next"), Is.EqualTo(from));
        Assert.That(repository.Head(start), Is.EqualTo(from));
        Assert.That(row.Output, Does.Contain($"on top of {start} at {from[..8]}"));
    }

    [Test, Category("Unit")]
    public async Task ApproveAsync_ExistingWorkflowBranch_ContinuesIt() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        WorkflowRepository repository = WorkflowRepository.Create(github.Root);
        repository.Change("workflow/next", Ci, "on: create\n");
        string from = repository.Head("workflow/next");
        using ScriptRequestFixture fixture = await HostAsync(github);

        ScriptRequest row = await RunAsync(fixture, "workflow/next", File(Ci, "on: create\n", "on: fork\n"));

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded), row.Output);
        Assert.That(repository.Parent("workflow/next"), Is.EqualTo(from));
    }

    [Test, Category("Unit")]
    public async Task ApproveAsync_DevInARepositoryWithoutIt_WritesNothing() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        WorkflowRepository repository = WorkflowRepository.Create(github.Root, false);
        using ScriptRequestFixture fixture = await HostAsync(github);

        ScriptRequest row = await RunAsync(fixture, "dev", File(Ci, CiText, "on: fork\n"));

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Does.Contain("origin has no branch dev"));
        Assert.That(repository.Has("dev"), Is.False);
    }

    [Test, Category("Unit")]
    public async Task ApproveAsync_TargetMovingBeforeThePush_FailsAndKeepsWhatArrived() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        WorkflowRepository repository = WorkflowRepository.Create(github.Root);
        string arrived = "";
        github.BeforePush = () => {
            repository.Change("dev", Ci, "on: create\n");
            arrived = repository.Head("dev");
        };
        using ScriptRequestFixture fixture = await HostAsync(github);

        ScriptRequest row = await RunAsync(fixture, "dev", File(Ci, CiText, "on: fork\n"));

        Assert.That(arrived, Is.Not.Empty, row.Output);
        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Does.Contain("refused before it was sent, dev was not moved"));
        Assert.That(repository.Head("dev"), Is.EqualTo(arrived));
    }

    [TestCase(1), Category("Unit")]
    [TestCase(int.MaxValue)]
    public async Task ApproveAsync_AnswerToThePushLost_IsUnknown(int lost) {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        WorkflowRepository repository = WorkflowRepository.Create(github.Root);
        github.LostPushAnswers = lost;
        using ScriptRequestFixture fixture = await HostAsync(github);

        ScriptRequest row = await RunAsync(fixture, "dev", File(Ci, CiText, "on: fork\n"));

        Assert.That(github.Pushes, Is.GreaterThan(0), row.Output);
        Assert.That(repository.Read("dev", Ci), Is.EqualTo("on: fork\n"), row.Output);
        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Unknown), row.Output);
        Assert.That(row.Output, Does.Contain("the push to dev was not confirmed").And.Not.Contain("Done:"));
    }

    [Test, Category("Unit")]
    public async Task ApproveAsync_ExecutableWorkflowChanged_BecomesANormalFile() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        WorkflowRepository repository = WorkflowRepository.Create(github.Root);
        string before = repository.Mode("dev", Old);
        using ScriptRequestFixture fixture = await HostAsync(github);

        ScriptRequest row = await RunAsync(fixture, "dev", File(Old, OldText, "on: fork\n"));

        Assert.That(before, Is.EqualTo("100755"));
        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded), row.Output);
        Assert.That(repository.Mode("dev", Old), Is.EqualTo("100644"));
    }

    [Test, Category("Unit")]
    public async Task ApproveAsync_PushDeclinedByTheServer_IsUnknown() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        WorkflowRepository repository = WorkflowRepository.Create(github.Root);
        string dev = repository.Head("dev");
        repository.DeclinePushes();
        using ScriptRequestFixture fixture = await HostAsync(github);

        ScriptRequest row = await RunAsync(fixture, "dev", File(Ci, CiText, "on: fork\n"));

        Assert.That(row.Output, Does.Contain("[remote rejected]"));
        Assert.That(row.Output, Does.EndWith("the push to dev was not confirmed\n").And.Not.Contain("Done:"));
        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Unknown), row.Output);
        Assert.That(repository.Head("dev"), Is.EqualTo(dev));
    }

    [Test, Category("Unit")]
    public async Task ApproveAsync_FilesInTheRun_AreNotWritableByTheScript() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        WorkflowRepository.Create(github.Root);
        using ScriptRequestFixture fixture = await HostAsync(github);
        ScriptRequestFixture.WriteScript(fixture.Scripts, "workflow", System.IO.File.ReadAllText(Path.Combine(fixture.Scripts, "workflow.json")),
            "cat \"$DIVOID_FILES/0/path\"; echo; (echo x >\"$DIVOID_FILES/0/new\") 2>/dev/null || echo kept; " +
            "touch \"$DIVOID_FILES/1\" 2>/dev/null || echo closed; cat \"$DIVOID_FILES/0/new\"; echo \"$#\"\n");

        ScriptRequest row = await RunAsync(fixture, "dev", File(Ci, CiText, "on: fork\n"));

        Assert.That(row.Output, Is.EqualTo($"{Ci}\nkept\nclosed\non: fork\n2\n"));
    }
}
