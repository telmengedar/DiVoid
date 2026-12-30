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

    static async Task<ScriptRequest> RunAsync(ScriptRequestFixture fixture, string commit) {
        (HttpStatusCode created, string body) = await fixture.PromoteAsync(commit);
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

    [Test, Category("Unit")]
    public async Task ApproveAsync_CommitOnDev_FastForwardsTheTargetToExactlyThatCommit() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        PromoteRepository repository = PromoteRepository.Create(github.Root);
        using ScriptRequestFixture fixture = await HostAsync(github);
        fixture.UseShippedPromote();

        ScriptRequest row = await RunAsync(fixture, repository.Next);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded), row.Output);
        Assert.That(repository.Head("master"), Is.EqualTo(repository.Next));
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
    public async Task ApproveAsync_ScriptInItsClone_SeesCommitsAloneAsTheScriptUserAndNoAppKey() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        PromoteRepository repository = PromoteRepository.Create(github.Root);
        using ScriptRequestFixture fixture = await HostAsync(github);
        fixture.UseShippedPromote();
        ScriptRequestFixture.WriteScript(fixture.Scripts, "promote",
            File.ReadAllText(Path.Combine(fixture.Scripts, "promote.json")),
            "echo \"owner=$(stat -c %u .git)\"\n" +
            "git cat-file --batch-all-objects --batch-check='%(objecttype)' 2>/dev/null | sort -u\n" +
            "ls\n" +
            "echo \"token=$GITHUB_TOKEN\"\n" +
            "printenv\n");

        ScriptRequest row = await RunAsync(fixture, repository.Next);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded), row.Output);
        Assert.That(row.Output, Does.StartWith("owner=47339\ncommit\ntoken=***\n"));
        Assert.That(row.Output, Does.Contain("GIT_TERMINAL_PROMPT=0"));
        Assert.That(row.Output, Does.Not.Contain(github.Issued.Single()).And.Not.Contain("PRIVATE KEY").And.Not.Contain("Scripts"));
    }
}
