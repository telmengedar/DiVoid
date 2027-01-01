using System.Net;
using Backend.Models.ScriptRequests;
using Backend.Services.Settings;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Scripts which work in a repository: offered only with an app key, run with a token which lasts one run.</summary>
[TestFixture, Parallelizable]
public sealed class ScriptRequestGitHubTests {
    static async Task<ScriptRequestDetails> ApprovedAsync(ScriptRequestFixture fixture, string repository = GitHubStandIn.Repository) {
        fixture.UseShippedPromote();
        (HttpStatusCode created, string body) = await fixture.PromoteAsync(repository: repository);
        Assert.That(created, Is.EqualTo(HttpStatusCode.OK), body);
        ScriptRequestDetails request = Json.Read<ScriptRequestDetails>(body);
        (HttpStatusCode approved, string answer) = await fixture.ApproveAsync(request.Id, fixture.Token(fixture.ReleaserId));
        Assert.That(approved, Is.EqualTo(HttpStatusCode.OK), answer);
        return request;
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_PromoteWithoutAppKey_IsUnknown() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        fixture.UseShippedPromote();

        (HttpStatusCode status, string body) = await fixture.PromoteAsync();

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
        Assert.That(body, Does.Contain("Unknown script 'promote'"));
    }

    [TestCase("Scripts:GitHubAppId", GitHubStandIn.AppId), Parallelizable, Category("Unit")]
    [TestCase("Scripts:GitHubPrivateKey", "a key without its app")]
    public async Task CreateAsync_PromoteWithHalfAnApp_IsUnknown(string key, string value) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: new() { [key] = value });
        fixture.UseShippedPromote();

        (HttpStatusCode status, string body) = await fixture.PromoteAsync();

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
        Assert.That(body, Does.Contain("Unknown script 'promote'"));
    }

    [TestCase("master"), Parallelizable, Category("Unit")]
    [TestCase("main")]
    public async Task CreateAsync_PromoteWithAppKey_LinksTheComparisonFromTargetToCommit(string target) {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(github: github);
        fixture.UseShippedPromote();

        (HttpStatusCode status, string body) = await fixture.PromoteAsync(target: target);

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That(Json.Read<ScriptRequestDetails>(body).Link,
            Is.EqualTo($"https://github.com/owner/name/compare/refs/heads/{target}...{ScriptRequestFixture.Commit}"));
        Assert.That(github.Issued, Is.Empty);
    }

    [TestCase("0123456", "master"), Parallelizable, Category("Unit")]
    [TestCase("dev", "master")]
    [TestCase(ScriptRequestFixture.Commit, "dev")]
    public async Task CreateAsync_PromoteWithoutFullCommitOrReleaseBranch_IsRefused(string commit, string target) {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(github: github);
        fixture.UseShippedPromote();

        (HttpStatusCode status, string body) = await fixture.PromoteAsync(commit, target);

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
        Assert.That(body, Does.Contain("is not allowed"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_ScriptNeedingAToken_HasOneForThatRepositoryAloneUntilTheRunEnds() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(github: github);
        ScriptRequestDetails request = await ApprovedAsync(fixture);

        await fixture.WaitForRunsAsync(1);
        ScriptCheckout checkout = fixture.Runner.Runs.Single().Checkout!;
        string[] during = github.Live.Keys.ToArray();
        fixture.Runner.End(new(0, "done"));
        ScriptRequest row = await fixture.WaitForAsync(request.Id, ScriptRequestState.Succeeded);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded));
        Assert.That(checkout.Address, Is.EqualTo($"{github.Addresses.Git}/owner/name.git"));
        Assert.That(during, Is.EqualTo(new[] { checkout.Token }));
        Assert.That(github.Live, Is.Empty);
        Assert.That(github.Grants.Single(), Is.EqualTo("{\"repositories\":[\"name\"],\"permissions\":{\"contents\":\"write\"}}"));
    }

    [TestCase(null, "{\"contents\":\"write\"}"), Parallelizable, Category("Unit")]
    [TestCase("read", "{\"contents\":\"write\"}")]
    [TestCase("write", "{\"contents\":\"write\",\"workflows\":\"write\"}")]
    public async Task ApproveAsync_Promote_AsksForTheWorkflowRightOnlyWhenTheAppMayWriteThem(string? held, string permissions) {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        github.Workflows = held;
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(github: github);
        ScriptRequestDetails request = await ApprovedAsync(fixture);

        await fixture.WaitForRunsAsync(1);
        fixture.Runner.End(new(0, "done"));
        ScriptRequest row = await fixture.WaitForAsync(request.Id, ScriptRequestState.Succeeded);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded), row.Output);
        Assert.That(github.Grants.Single(), Is.EqualTo($"{{\"repositories\":[\"name\"],\"permissions\":{permissions}}}"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_ScriptWithoutTheWorkflowMark_AsksForContentsOnlyThoughTheAppHoldsTheRight() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        github.Workflows = "write";
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(github: github);
        fixture.UseShippedPromote();
        string declaration = Path.Combine(fixture.Scripts, "promote.json");
        File.WriteAllText(declaration, File.ReadAllText(declaration).Replace("\"githubWorkflows\": \"ifGranted\",", ""));
        Assert.That(File.ReadAllText(declaration), Does.Not.Contain("githubWorkflows"));
        (HttpStatusCode created, string body) = await fixture.PromoteAsync();
        Assert.That(created, Is.EqualTo(HttpStatusCode.OK), body);
        long id = Json.Read<ScriptRequestDetails>(body).Id;
        (HttpStatusCode approved, string answer) = await fixture.ApproveAsync(id, fixture.Token(fixture.ReleaserId));
        Assert.That(approved, Is.EqualTo(HttpStatusCode.OK), answer);

        await fixture.WaitForRunsAsync(1);
        fixture.Runner.End(new(0, "done"));
        await fixture.WaitForAsync(id, ScriptRequestState.Succeeded);

        Assert.That(github.Grants.Single(), Is.EqualTo("{\"repositories\":[\"name\"],\"permissions\":{\"contents\":\"write\"}}"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_WorkflowChange_RunsWithTheWorkflowRightAndTheFrozenFiles() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        github.Workflows = "write";
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(github: github);
        fixture.UseShipped("workflow");
        (HttpStatusCode created, string body) = await fixture.WorkflowAsync("dev",
            new ScriptFile { Path = ".github/workflows/ci.yml", OldText = "a\n", NewText = "b\n" });
        Assert.That(created, Is.EqualTo(HttpStatusCode.OK), body);
        ScriptRequestDetails request = Json.Read<ScriptRequestDetails>(body);
        long id = request.Id;
        (HttpStatusCode approved, string answer) = await fixture.ApproveAsync(id, fixture.Token(fixture.ReleaserId), request.Checksum);
        Assert.That(approved, Is.EqualTo(HttpStatusCode.OK), answer);

        await fixture.WaitForRunsAsync(1);
        ScriptRun run = fixture.Runner.Runs.Single();
        fixture.Runner.End(new(0, "done"));
        await fixture.WaitForAsync(id, ScriptRequestState.Succeeded);

        Assert.That(github.Grants.Single(), Is.EqualTo("{\"repositories\":[\"name\"],\"permissions\":{\"contents\":\"write\",\"workflows\":\"write\"}}"));
        Assert.That(run.Arguments, Is.EqualTo(new[] { "owner/name", "dev" }));
        Assert.That(run.Files!.Select(file => (file.Path, file.OldText, file.NewText)),
            Is.EqualTo(new[] { (".github/workflows/ci.yml", "a\n", "b\n") }));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_WorkflowChangeWhileTheAppHoldsNoWorkflowRight_FailsWithoutStartingTheScript() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(github: github);
        fixture.UseShipped("workflow");
        (HttpStatusCode created, string body) = await fixture.WorkflowAsync("dev",
            new ScriptFile { Path = ".github/workflows/ci.yml", OldText = "a\n", NewText = "b\n" });
        Assert.That(created, Is.EqualTo(HttpStatusCode.OK), body);
        ScriptRequestDetails request = Json.Read<ScriptRequestDetails>(body);
        long id = request.Id;
        (HttpStatusCode approved, string answer) = await fixture.ApproveAsync(id, fixture.Token(fixture.ReleaserId), request.Checksum);
        Assert.That(approved, Is.EqualTo(HttpStatusCode.OK), answer);

        ScriptRequest row = await fixture.WaitForAsync(id, ScriptRequestState.Failed);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed));
        Assert.That(row.Output, Is.EqualTo("[DiVoid did not start the script: no GitHub token with the right to change workflows]"));
        Assert.That(fixture.Runner.Runs, Is.Empty);
        Assert.That(github.Issued, Is.Empty);
        Assert.That(fixture.Logs.Messages, Has.Some.Contains("GitHub answered 422"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_HostStoppingDuringTheRun_StillRevokesTheToken() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(github: github);
        ScriptRequestDetails request = await ApprovedAsync(fixture);
        await fixture.WaitForRunsAsync(1);
        Assert.That(github.Live, Has.Count.EqualTo(1));

        await fixture.StopAsync();

        Assert.That((await fixture.RowAsync(request.Id)).State, Is.EqualTo(ScriptRequestState.Unknown));
        Assert.That(github.Live, Is.Empty);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_RunnerThrows_RevokesTheToken() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(github: github);
        ScriptRequestDetails request = await ApprovedAsync(fixture);
        await fixture.WaitForRunsAsync(1);

        fixture.Runner.Fail();
        ScriptRequest row = await fixture.WaitForAsync(request.Id, ScriptRequestState.Unknown);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Unknown));
        Assert.That(github.Issued, Has.Count.EqualTo(1));
        Assert.That(github.Live, Is.Empty);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_AppNotInstalledOnTheRepository_FailsWithoutStartingTheScript() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(github: github);
        await fixture.Services.GetRequiredService<ISettingStore>()
            .Set(ScriptRequestFixture.RepositoriesSetting, new object[] { "owner/other" }, null);
        ScriptRequestDetails request = await ApprovedAsync(fixture, "owner/other");

        ScriptRequest row = await fixture.WaitForAsync(request.Id, ScriptRequestState.Failed);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed));
        Assert.That(row.Output, Does.Contain("no GitHub token"));
        Assert.That(fixture.Runner.Runs, Is.Empty);
        Assert.That(github.Issued, Is.Empty);
        Assert.That(fixture.Logs.Messages, Has.Some.Contains("GitHub answered 404 to GET /repos/owner/other/installation"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_RevocationRefused_KeepsTheResultAndLogsIt() {
        await using GitHubStandIn github = await GitHubStandIn.StartAsync();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(github: github);
        github.RefusesRevocation = true;
        ScriptRequestDetails request = await ApprovedAsync(fixture);
        await fixture.WaitForRunsAsync(1);

        fixture.Runner.End(new(0, "done"));
        ScriptRequest row = await fixture.WaitForAsync(request.Id, ScriptRequestState.Succeeded);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded));
        Assert.That(github.Live, Has.Count.EqualTo(1));
        Assert.That(fixture.Logs.Messages, Has.Some.Contains("script-request.token.unrevoked"));
    }
}
