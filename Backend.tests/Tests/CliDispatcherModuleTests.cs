using Backend.Cli;
using Backend.tests.Fixtures;
using NUnit.Framework;

namespace Backend.tests.Tests;

/// <summary>
/// runs the CLI verbs in-process with modules and checks which of their members the verbs call
/// </summary>
[TestFixture, NonParallelizable]
[Description("Console streams and environment variables are process-wide, so this fixture must not overlap other tests.")]
public class CliDispatcherModuleTests {

    [Test]
    [Description("The backfill verb registers the services of each module once and never runs its schema step or maps its endpoints.")]
    public async Task RunAsync_BackfillWithModules_InvokesOnlyModuleServices() {
        RecordingModule first = new();
        RecordingModule second = new();

        CliResult result = await CliInProcess.RunAsync(() => CliDispatcher.RunAsync(["backfill-embeddings"], first, second));

        Assert.That(result.StdErr, Does.Contain("event=cli.backfill-embeddings exitCode=0"), "the verb must have run, otherwise the module counts prove nothing");
        Assert.Multiple(() => {
            Assert.That(result.ExitCode, Is.Zero);
            Assert.That(first.ServiceCalls, Is.EqualTo(1));
            Assert.That(second.ServiceCalls, Is.EqualTo(1));
            Assert.That(first.SchemaCalls + second.SchemaCalls, Is.Zero);
            Assert.That(first.EndpointCalls + second.EndpointCalls, Is.Zero);
        });
    }

    [Test]
    [Description("The import-guides verb registers the services of each module once and never runs its schema step or maps its endpoints.")]
    public async Task RunAsync_ImportGuidesWithModules_InvokesOnlyModuleServices() {
        RecordingModule module = new();

        CliResult result = await CliInProcess.RunAsync(() => CliDispatcher.RunAsync(["import-guides", GuideEnvironment.ShippedDirectory], module));

        Assert.That(result.StdErr, Does.Contain("event=cli.import-guides exitCode=0"), "the verb must have run, otherwise the module counts prove nothing");
        Assert.Multiple(() => {
            Assert.That(result.ExitCode, Is.Zero);
            Assert.That(module.ServiceCalls, Is.EqualTo(1));
            Assert.That(module.SchemaCalls + module.EndpointCalls, Is.Zero);
        });
    }

    [Test]
    [Description("The layout-nodes verb stays core-only and calls no member of a module.")]
    public async Task RunAsync_LayoutNodesWithModules_InvokesNoModule() {
        RecordingModule module = new();

        CliResult result = await CliInProcess.RunAsync(() => CliDispatcher.RunAsync(["layout-nodes"], module));

        Assert.That(result.StdErr, Does.Contain("event=cli.layout-nodes exitCode=0"), "the verb must have run, otherwise the module counts prove nothing");
        Assert.Multiple(() => {
            Assert.That(result.ExitCode, Is.Zero);
            Assert.That(module.ServiceCalls + module.SchemaCalls + module.EndpointCalls, Is.Zero);
        });
    }
}
