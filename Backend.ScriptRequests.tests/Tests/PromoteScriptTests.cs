using System.Net;
using Backend.Models.Messages;
using Backend.Models.ScriptRequests;
using Backend.Services.ScriptRequests;
using Backend.tests.Fixtures;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>A Yes to the shipped promote script, run as the script user against a repository served over HTTP.</summary>
[TestFixture, NonParallelizable]
[Description("Runs share the script user; only a root process on Linux can start them.")]
public sealed class PromoteScriptTests {
    [SetUp]
    public void RequireRoot() {
        if (!OperatingSystem.IsLinux() || !Environment.IsPrivilegedProcess)
            Assert.Ignore("Switching the user needs a root process on Linux.");
    }

    static Task<ScriptRequestFixture> HostAsync(GitHubStandIn github) =>
        ScriptRequestFixture.CreateAsync(github: github, processes: new ProcessScriptRunner(new ScriptLimits()));

    static void ReplacePromote(ScriptRequestFixture fixture, params string[] lines) => ScriptRequestFixture.WriteScript(fixture.Scripts,
        "promote", File.ReadAllText(Path.Combine(fixture.Scripts, "promote.json")), string.Join('\n', lines) + "\n");

    static async Task<ScriptRequest> RunAsync(ScriptRequestFixture fixture, string commit, string target = "master") {
        (HttpStatusCode created, string body) = await fixture.PromoteAsync(commit, target);
        Assert.That(created, Is.EqualTo(HttpStatusCode.OK), body);
        long id = Json.Read<ScriptRequestDetails>(body).Id;
        (HttpStatusCode approved, string answer) = await fixture.ApproveAsync(id, fixture.Token(fixture.ReleaserId));
        Assert.That(approved, Is.EqualTo(HttpStatusCode.OK), answer);

        ScriptRequest row = await fixture.RowAsync(id);
        for (int attempt = 0; attempt < 1500 && row.State == ScriptRequestState.Running; attempt++) {
            await Task.Delay(20);
            row = await fixture.RowAsync(id);
        }

        return row;
    }

    [TestCase("master", "main"), Category("Unit")]
    [TestCase("main", "master")]
    public async Task ApproveAsync_CommitOnDev_FastForwardsTheRequestedBranchAloneToExactlyThatCommit(string target, string other) {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        PromoteRepository repository = PromoteRepository.Create(github.Root);
        using ScriptRequestFixture fixture = await HostAsync(github);
        fixture.UseShippedPromote();

        ScriptRequest row = await RunAsync(fixture, repository.Next, target);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded), row.Output);
        Assert.That(repository.Head(target), Is.EqualTo(repository.Next));
        Assert.That(repository.Head(other), Is.EqualTo(repository.Released));
        Assert.That(repository.Head("dev"), Is.EqualTo(repository.Last));
        Assert.That(row.Output, Does.Contain("Add the login").And.Contain("Stays on dev (1):").And.Contain("Add the export"));
        Assert.That(github.Issued, Has.Count.EqualTo(1));
        Assert.That(github.Live, Is.Empty);
        Message message = (await fixture.MessagesAsync()).Single();
        string token = github.Issued.Single();
        Assert.That(row.Output, Does.Not.Contain(token).And.Not.Contain("***"));
        Assert.That(message.Body, Does.Not.Contain(token));
        Assert.That(fixture.Logs.Messages, Has.None.Contains(token).And.None.Contains("PRIVATE KEY"));
    }

    [Test, Category("Unit")]
    public async Task ApproveAsync_CommitNotOnDev_FailsAndChangesNothing() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        PromoteRepository repository = PromoteRepository.Create(github.Root);
        using ScriptRequestFixture fixture = await HostAsync(github);
        fixture.UseShippedPromote();

        ScriptRequest row = await RunAsync(fixture, repository.Foreign);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Does.Contain("is not on dev"));
        Assert.That(repository.Head("master"), Is.EqualTo(repository.Released));
        Assert.That(repository.Head("dev"), Is.EqualTo(repository.Last));
        Assert.That(github.Live, Is.Empty);
    }

    [Test, Category("Unit")]
    public async Task ApproveAsync_TargetWithCommitsOfItsOwn_FailsAndChangesNothing() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        PromoteRepository repository = PromoteRepository.Create(github.Root);
        string hotfix = repository.Hotfix();
        using ScriptRequestFixture fixture = await HostAsync(github);
        fixture.UseShippedPromote();

        ScriptRequest row = await RunAsync(fixture, repository.Next);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Does.Contain("a fast-forward is not possible"));
        Assert.That(repository.Head("master"), Is.EqualTo(hotfix));
        Assert.That(github.Live, Is.Empty);
    }

    [Test, Category("Unit")]
    public async Task ApproveAsync_CommitTheTargetAlreadyHas_SucceedsAndChangesNothing() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        PromoteRepository repository = PromoteRepository.Create(github.Root);
        using ScriptRequestFixture fixture = await HostAsync(github);
        fixture.UseShippedPromote();

        ScriptRequest row = await RunAsync(fixture, repository.Released);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded), row.Output);
        Assert.That(row.ExitCode, Is.EqualTo(0));
        Assert.That(row.Output, Does.Contain("Nothing to do"));
        Assert.That(repository.Head("master"), Is.EqualTo(repository.Released));
    }

    [Test, Category("Unit")]
    public async Task ApproveAsync_TargetMovingBeforeThePush_FailsAndKeepsWhatArrived() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        PromoteRepository repository = PromoteRepository.Create(github.Root);
        string hotfix = "";
        github.BeforePush = () => hotfix = repository.Hotfix();
        using ScriptRequestFixture fixture = await HostAsync(github);
        fixture.UseShippedPromote();

        ScriptRequest row = await RunAsync(fixture, repository.Next);

        Assert.That(hotfix, Is.Not.Empty, row.Output);
        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Does.Contain("[rejected]"));
        Assert.That(row.Output, Does.EndWith("refused before it was sent, master was not moved\n").And.Not.Contain("\nDone\n"));
        Assert.That(repository.Head("master"), Is.EqualTo(hotfix));
    }

    [TestCase("refs/tags/origin/dev"), Category("Unit")]
    [TestCase("refs/heads/origin/dev")]
    public async Task ApproveAsync_RefNamedAsDev_StillRefusesACommitWhichIsNotOnDev(string name) {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        PromoteRepository repository = PromoteRepository.Create(github.Root);
        if (name.StartsWith("refs/heads/"))
            repository.SetDefaultBranch("origin/dev", repository.Foreign);
        else
            repository.SetRef(name, repository.Foreign);
        using ScriptRequestFixture fixture = await HostAsync(github);
        fixture.UseShippedPromote();

        ScriptRequest row = await RunAsync(fixture, repository.Foreign);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Does.Contain("is not on dev"));
        Assert.That(repository.Head("master"), Is.EqualTo(repository.Released));
    }

    [TestCase("refs/tags/origin/master"), Category("Unit")]
    [TestCase("refs/heads/origin/master")]
    public async Task ApproveAsync_RefNamedAsTheTarget_StillMovesTheTarget(string name) {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        PromoteRepository repository = PromoteRepository.Create(github.Root);
        if (name.StartsWith("refs/heads/"))
            repository.SetDefaultBranch("origin/master", repository.Last);
        else
            repository.SetRef(name, repository.Last);
        using ScriptRequestFixture fixture = await HostAsync(github);
        fixture.UseShippedPromote();

        ScriptRequest row = await RunAsync(fixture, repository.Next);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded), row.Output);
        Assert.That(repository.Head("master"), Is.EqualTo(repository.Next));
    }

    [TestCase("refs/tags/"), Category("Unit")]
    [TestCase("refs/heads/")]
    public async Task ApproveAsync_RefNamedAsTheCommit_MovesTheTargetToTheApprovedCommit(string space) {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        PromoteRepository repository = PromoteRepository.Create(github.Root);
        if (space == "refs/heads/")
            repository.SetDefaultBranch(repository.Next, repository.Last);
        else
            repository.SetRef(space + repository.Next, repository.Last);
        using ScriptRequestFixture fixture = await HostAsync(github);
        fixture.UseShippedPromote();

        ScriptRequest row = await RunAsync(fixture, repository.Next);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded), row.Output);
        Assert.That(repository.Head("master"), Is.EqualTo(repository.Next));
    }

    [Test, Category("Unit")]
    public async Task ApproveAsync_IdOfATagObject_FailsAndChangesNothing() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        PromoteRepository repository = PromoteRepository.Create(github.Root);
        string tag = repository.Annotate(repository.Next);
        using ScriptRequestFixture fixture = await HostAsync(github);
        fixture.UseShippedPromote();

        ScriptRequest row = await RunAsync(fixture, tag);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Does.Contain("is not a commit"));
        Assert.That(repository.Head("master"), Is.EqualTo(repository.Released));
    }

    [Test, Category("Unit")]
    public async Task ApproveAsync_TargetElsewhereAfterThePush_IsUnknown() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        PromoteRepository repository = PromoteRepository.Create(github.Root);
        github.AfterPush = () => repository.SetRef("refs/heads/master", repository.Last);
        using ScriptRequestFixture fixture = await HostAsync(github);
        fixture.UseShippedPromote();

        ScriptRequest row = await RunAsync(fixture, repository.Next);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Unknown), row.Output);
        Assert.That(row.Output, Does.Contain("after the push master is at").And.Not.Contain("Done:"));
    }

    [TestCase(1), Category("Unit")]
    [TestCase(int.MaxValue)]
    public async Task ApproveAsync_AnswerToThePushLost_IsUnknown(int lost) {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        PromoteRepository repository = PromoteRepository.Create(github.Root);
        github.LostPushAnswers = lost;
        using ScriptRequestFixture fixture = await HostAsync(github);
        fixture.UseShippedPromote();

        ScriptRequest row = await RunAsync(fixture, repository.Next);

        Assert.That(github.Pushes, Is.EqualTo(2), row.Output);
        Assert.That(repository.Head("master"), Is.EqualTo(repository.Next), row.Output);
        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Unknown), row.Output);
        Assert.That(row.Output, Does.EndWith("the push to master was not confirmed\n").And.Not.Contain("\nDone\n"));
        Assert.That((await fixture.MessagesAsync()).Single().Body,
            Does.Contain("State: unknown").And.Contain("Look at the target before asking again."));
    }

    [Test, Category("Unit")]
    public async Task ApproveAsync_LookAtTheServerFailingAfterThePush_IsUnknown() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        PromoteRepository repository = PromoteRepository.Create(github.Root);
        github.AfterPush = github.Live.Clear;
        using ScriptRequestFixture fixture = await HostAsync(github);
        fixture.UseShippedPromote();

        ScriptRequest row = await RunAsync(fixture, repository.Next);

        Assert.That(repository.Head("master"), Is.EqualTo(repository.Next), row.Output);
        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Unknown), row.Output);
        Assert.That(row.Output, Does.Not.Contain("Done:"));
    }

    [Test, Category("Unit")]
    public async Task ApproveAsync_TimeLimitAfterThePush_IsUnknown() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        PromoteRepository repository = PromoteRepository.Create(github.Root);
        github.AfterPush = () => Thread.Sleep(TimeSpan.FromSeconds(15));
        using ScriptRequestFixture fixture = await HostAsync(github);
        fixture.UseShippedPromote();
        string declaration = File.ReadAllText(Path.Combine(fixture.Scripts, "promote.json"));
        ScriptRequestFixture.WriteScript(fixture.Scripts, "promote", "{\"timeLimitSeconds\":10," + declaration.TrimStart()[1..],
            File.ReadAllText(Path.Combine(fixture.Scripts, "promote.sh")));

        ScriptRequest row = await RunAsync(fixture, repository.Next);

        Assert.That(repository.Head("master"), Is.EqualTo(repository.Next), row.Output);
        Assert.That(row.Output, Does.Contain("time limit"));
        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Unknown), row.Output);
    }

    [Test, Category("Unit")]
    public async Task ApproveAsync_PushDeclinedByTheServer_IsUnknown() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        PromoteRepository repository = PromoteRepository.Create(github.Root);
        repository.DeclinePushes();
        using ScriptRequestFixture fixture = await HostAsync(github);
        fixture.UseShippedPromote();

        ScriptRequest row = await RunAsync(fixture, repository.Next);

        Assert.That(row.Output, Does.Contain("[remote rejected]"));
        Assert.That(row.Output, Does.EndWith("the push to master was not confirmed\n").And.Not.Contain("\nDone\n"));
        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Unknown), row.Output);
        Assert.That(repository.Head("master"), Is.EqualTo(repository.Released));
    }

    [TestCase("HEAD/x"), Category("Unit")]
    [TestCase("HEAD/x/y")]
    public async Task ApproveAsync_BranchBelowHead_StillMovesTheTarget(string branch) {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        PromoteRepository repository = PromoteRepository.Create(github.Root);
        repository.SetRef("refs/heads/" + branch, repository.Foreign);
        using ScriptRequestFixture fixture = await HostAsync(github);
        fixture.UseShippedPromote();

        ScriptRequest row = await RunAsync(fixture, repository.Next);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded), row.Output);
        Assert.That(repository.Head("master"), Is.EqualTo(repository.Next));
    }

    [Test, Category("Unit")]
    public async Task ApproveAsync_ScriptInItsClone_SeesCommitsAloneAsTheScriptUserAndNoAppKey() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        PromoteRepository repository = PromoteRepository.Create(github.Root);
        using ScriptRequestFixture fixture = await HostAsync(github);
        fixture.UseShippedPromote();
        repository.SetRef("refs/tags/v1", repository.Released);
        ReplacePromote(fixture,
            "echo \"owner=$(stat -c %u .git)\"",
            "git cat-file --batch-all-objects --batch-check='%(objecttype)' 2>/dev/null | sort -u",
            "ls",
            "git tag",
            "echo \"token=$GITHUB_TOKEN\"",
            "printenv");

        ScriptRequest row = await RunAsync(fixture, repository.Next);

        string token = github.Issued.Single();
        string mask = new('*', token.Length);
        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded), row.Output);
        Assert.That(row.Output, Does.StartWith($"owner=47339\ncommit\ntoken={mask}\n"));
        Assert.That(row.Output, Does.Contain("GIT_TERMINAL_PROMPT=0").And.Contain($"GITHUB_TOKEN={mask}"));
        Assert.That(row.Output, Does.Not.Contain(token).And.Not.Contain("PRIVATE KEY").And.Not.Contain("Scripts"));
        Message message = (await fixture.MessagesAsync()).Single();
        Assert.That(message.Body, Does.Contain($"token={mask}").And.Not.Contain(token));
        Assert.That(fixture.Logs.Messages, Has.None.Contains(token).And.None.Contains("PRIVATE KEY"));
    }

    [Test, Category("Unit")]
    public async Task ApproveAsync_ScriptAskingGitForCredentials_GetsTheTokenForTheGitHubHostAlone() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        PromoteRepository repository = PromoteRepository.Create(github.Root);
        using ScriptRequestFixture fixture = await HostAsync(github);
        fixture.UseShippedPromote();
        ReplacePromote(fixture,
            "echo \"url=$(git remote get-url origin)\" | git credential fill",
            "echo url=https://elsewhere.example | git credential fill 2>/dev/null || echo refused");

        ScriptRequest row = await RunAsync(fixture, repository.Next);

        string mask = new('*', github.Issued.Single().Length);
        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded), row.Output);
        Assert.That(row.Output, Does.Contain($"password={mask}\n"));
        Assert.That(row.Output, Does.EndWith("refused\n"));
        Assert.That(row.Output.Split("password=").Length, Is.EqualTo(2));
    }
}
