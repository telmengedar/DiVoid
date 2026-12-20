using Backend.Cli;
using Backend.tests.Fixtures;
using Microsoft.Data.Sqlite;
using NUnit.Framework;

namespace Backend.tests.Tests;

/// <summary>
/// runs the CLI verbs in-process against a slow console and checks every logged line is written before the call returns
/// </summary>
[TestFixture, NonParallelizable]
[Description("Console streams and environment variables are process-wide, so this fixture must not overlap other tests.")]
public class CliDispatcherOutputDrainTests
{
    static readonly TimeSpan WriteDelay = TimeSpan.FromMilliseconds(50);
    const string Pepper = "drain-test-pepper-value-that-is-at-least-32-bytes-00";

    static async Task<(int ExitCode, string Output, string Log)> RunWithSlowConsole(params string[] arguments)
    {
        string database = Path.Combine(Path.GetTempPath(), $"drain-cli-{Guid.NewGuid():N}.db3");
        string[] names = ["Database__Type", "Database__Source", "DIVOID_KEY_PEPPER"];
        string?[] originals = names.Select(Environment.GetEnvironmentVariable).ToArray();
        TextWriter originalOut = Console.Out;
        TextWriter originalError = Console.Error;
        StringWriter output = new();
        SlowRecordingWriter writer = new(WriteDelay);

        Environment.SetEnvironmentVariable("Database__Type", "Sqlite");
        Environment.SetEnvironmentVariable("Database__Source", database);
        Environment.SetEnvironmentVariable("DIVOID_KEY_PEPPER", Pepper);
        Console.SetOut(output);
        Console.SetError(writer);
        try {
            int exitCode = await CliDispatcher.RunAsync(arguments);
            return (exitCode, output.ToString(), writer.Text);
        } finally {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
            for (int i = 0; i < names.Length; i++)
                Environment.SetEnvironmentVariable(names[i], originals[i]);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            SqliteConnection.ClearAllPools();
            File.Delete(database);
        }
    }

    [Test]
    public async Task BackfillEmbeddings_SlowConsole_AllLinesWrittenBeforeReturn()
    {
        (int exitCode, _, string log) = await RunWithSlowConsole("backfill-embeddings", "--ids", "5, 7,9", "--long-only");

        Assert.That(log, Does.Contain("event=backfill.options ids=3 long_only=True"));
        Assert.That(log, Does.Contain("event=backfill.skip"));
        Assert.That(log, Does.Contain("event=cli.backfill-embeddings exitCode=0"));
        Assert.That(exitCode, Is.Zero);
    }

    [Test]
    public async Task LayoutNodes_SlowConsole_AllLinesWrittenBeforeReturn()
    {
        (int exitCode, _, string log) = await RunWithSlowConsole("layout-nodes");

        Assert.That(log, Does.Contain("event=layout.complete"));
        Assert.That(log, Does.Contain("event=cli.layout-nodes exitCode=0"));
        Assert.That(exitCode, Is.Zero);
    }

    [Test]
    [Description("layout-nodes registers no embedding producer and still runs to exit 0.")]
    public async Task RunAsync_LayoutNodesWithoutProducer_ExitsZero()
    {
        (int exitCode, _, string log) = await RunWithSlowConsole("layout-nodes");

        Assert.Multiple(() => {
            Assert.That(log, Does.Contain("event=layout.complete"));
            Assert.That(log, Does.Not.Contain("exitCode=1"));
            Assert.That(exitCode, Is.Zero);
        });
    }

    [Test]
    public async Task CreateAdmin_SlowConsole_LogLineWrittenBeforeReturn()
    {
        (int exitCode, string output, string log) = await RunWithSlowConsole("create-admin", "--name", "drain-admin");

        Assert.That(log, Does.Contain("event=cli.create-admin"));
        Assert.That(log, Does.Contain("exitCode=0"));
        Assert.That(output, Does.Contain("Key (store now"));
        Assert.That(output, Does.Not.Contain("event=cli.create-admin"));
        Assert.That(exitCode, Is.Zero);
    }

    [Test]
    public async Task UnknownVerb_ReturnsOne()
    {
        int exitCode = await CliDispatcher.RunAsync(["no-such-verb"]);

        Assert.That(exitCode, Is.EqualTo(1));
    }
}
