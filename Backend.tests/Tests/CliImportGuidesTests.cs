#nullable enable
using System.Net;
using Backend.Models.Nodes;
using Backend.tests.Fixtures;
using Microsoft.AspNetCore.Mvc.Testing;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>
/// runs the built backend executable with the import-guides verb and reads the result over HTTP
/// </summary>
[TestFixture, Parallelizable]
public class CliImportGuidesTests {

    static Task<CliResult> Run(string database, params string[] arguments) =>
        CliProcess.RunAsync(["import-guides", .. arguments], environment => {
            environment["Database__Type"] = "Sqlite";
            environment["Database__Source"] = database;
        });

    [Test, Parallelizable]
    public async Task RunAsync_ImportGuides_ServesPageAndFindsGuidesByName() {
        using TemporaryDirectory directory = new();
        string database = Path.Combine(directory.Path, "divoid.db3");

        CliResult result = await Run(database, GuideEnvironment.ShippedDirectory);

        Assert.That(result.ExitCode, Is.Zero, result.StdErr);
        Assert.That(result.StdErr, Does.Contain("event=cli.import-guides exitCode=0"));
        await using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory(databasePath: database);
        IHttpService http = TestSetup.HttpServiceFor(factory);
        using HttpResponseMessage page = await http.Get<HttpResponseMessage>(Rest.Path(TestSetup.BaseUrl, "api", "onboarding"));
        QueryParameters byName = new("name", "DiVoid guide: Documentation and obsolescence");
        using HttpResponseMessage listed = await http.Get<HttpResponseMessage>(Rest.PathQuery(byName, TestSetup.BaseUrl, "api", "nodes"));
        Assert.Multiple(async () => {
            Assert.That(page.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await page.Content.ReadAsStringAsync(), Is.EqualTo(await File.ReadAllTextAsync(Path.Combine(GuideEnvironment.ShippedDirectory, "getting-started.md"))));
            Assert.That(Json.Read<Page<NodeDetails>>(await listed.Content.ReadAsStringAsync()).Result, Has.Length.EqualTo(1));
        });
    }

    [Test, Parallelizable]
    public async Task RunAsync_ImportGuidesWithoutDirectory_ExitsOneWithUsage() {
        using TemporaryDirectory directory = new();

        CliResult result = await Run(Path.Combine(directory.Path, "divoid.db3"));

        Assert.That(result.StdErr, Does.Contain("Usage: import-guides <directory>"));
        Assert.That(result.ExitCode, Is.EqualTo(1));
    }

    [Test, Parallelizable]
    public async Task RunAsync_ImportGuidesFromMissingDirectory_ExitsOneNamingTheManifest() {
        using TemporaryDirectory directory = new();

        CliResult result = await Run(Path.Combine(directory.Path, "divoid.db3"), Path.Combine(directory.Path, "nowhere"));

        Assert.That(result.StdErr, Does.Contain("manifest.json"));
        Assert.That(result.StdErr, Does.Contain("event=cli.import-guides exitCode=1"));
        Assert.That(result.ExitCode, Is.EqualTo(1));
    }
}
