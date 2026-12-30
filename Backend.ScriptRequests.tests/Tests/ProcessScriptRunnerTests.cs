using System.Diagnostics;
using Backend.Models.ScriptRequests;
using Backend.Services.ScriptRequests;

namespace Backend.tests.Tests;

/// <summary>Real processes under the script user; only a root process on Linux can start them.</summary>
[TestFixture, NonParallelizable, System.Runtime.Versioning.SupportedOSPlatform("linux")]
[Description("Runs share the script user, whose processes each run ends, and the shared folders whose growth the disk limit watches. In a container they need an init which collects orphans.")]
public sealed class ProcessScriptRunnerTests {
    const long Megabyte = 1024 * 1024;

    [SetUp]
    public void RequireRoot() {
        if (!OperatingSystem.IsLinux() || !Environment.IsPrivilegedProcess)
            Assert.Ignore("Switching the user needs a root process on Linux.");
    }

    static Task<ScriptOutcome> RunAsync(string text, ScriptLimits? limits = null, int seconds = 30, string[]? arguments = null) =>
        new ProcessScriptRunner(limits ?? new ScriptLimits()).RunAsync(new(text, arguments ?? [], TimeSpan.FromSeconds(seconds)), default);

    static string[] ScriptProcesses() => Directory.EnumerateDirectories("/proc")
        .Where(entry => int.TryParse(Path.GetFileName(entry), out _))
        .Select(entry => {
            try {
                string status = File.ReadAllText(Path.Combine(entry, "status"));
                return status.Contains("Uid:\t47339\t") && !status.Contains("State:\tZ") ? entry : null;
            } catch (IOException) {
                return null;
            }
        })
        .OfType<string>()
        .ToArray();

    [Test, Category("Unit")]
    public void CanSwitchUser_RootProcess_IsTrue() => Assert.That(new ProcessScriptRunner(new ScriptLimits()).CanSwitchUser(), Is.True);

    [TestCase(UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead, false, true), Category("Unit")]
    [TestCase(UnixFileMode.UserRead, false, false)]
    [TestCase(UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead, true, true)]
    public void ReadsMountedSecrets_FileMountedAsKubernetesDoes_FollowsWhatCanBeOpened(UnixFileMode mode, bool unlistable, bool readable) {
        string volume = Path.Combine("/var/run/secrets", "divoid-test-" + Guid.NewGuid().ToString("N"));
        DirectoryInfo data = Directory.CreateDirectory(Path.Combine(volume, "..data"));
        try {
            string file = Path.Combine(data.FullName, "token");
            File.WriteAllText(file, "secret");
            File.SetUnixFileMode(file, mode);
            File.CreateSymbolicLink(Path.Combine(volume, "token"), Path.Combine("..data", "token"));
            UnixFileMode entered = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                                   UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            UnixFileMode listed = entered | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
            File.SetUnixFileMode(volume, unlistable ? entered : listed);
            File.SetUnixFileMode(data.FullName, unlistable ? entered : listed);

            Assert.That(new ProcessScriptRunner(new ScriptLimits()).ReadsMountedSecrets(), Is.EqualTo(readable));
        } finally {
            Directory.Delete(volume, true);
        }
    }

    [Test, Category("Unit")]
    public async Task RunAsync_Script_HasNoRightsAndNoneOfTheVariablesOfTheHost() {
        Environment.SetEnvironmentVariable("SCRIPT_TEST_MARKER", "visible");

        ScriptOutcome outcome = await RunAsync(
            "id -u; id -G; grep -E '^(NoNewPrivs|CapEff|CapBnd)' /proc/self/status; echo \"marker=${SCRIPT_TEST_MARKER:-none}\"; " +
            "cat /proc/$PPID/environ >/dev/null 2>&1 && echo parent-readable || echo parent-closed");

        Assert.That(outcome.ExitCode, Is.EqualTo(0), outcome.Output);
        Assert.That(outcome.Output, Does.StartWith("47339\n47339\n"));
        Assert.That(outcome.Output, Does.Contain("NoNewPrivs:\t1").And.Contain("CapEff:\t0000000000000000").And.Contain("CapBnd:\t0000000000000000"));
        Assert.That(outcome.Output, Does.Contain("marker=none").And.Contain("parent-closed"));
    }

    [Test, Category("Unit")]
    public async Task RunAsync_Script_SearchesNoRelativeFolderForCommands() {
        ScriptOutcome outcome = await RunAsync("printenv PATH");

        Assert.That(outcome.ExitCode, Is.EqualTo(0), outcome.Output);
        Assert.That(outcome.Output.Trim().Split(':'), Has.All.StartsWith("/"));
    }

    [Test, Category("Unit")]
    public async Task RunAsync_ParameterLookingLikeCode_IsPassedAsItIs() {
        ScriptOutcome outcome = await RunAsync("printf '%s|%s' \"$1\" \"$2\"", arguments: ["$(id)", "two words; echo"]);

        Assert.That(outcome.Output, Is.EqualTo("$(id)|two words; echo"));
    }

    [Test, Category("Unit")]
    public async Task RunAsync_ExitCodeAndBothStreams_AreReported() {
        ScriptOutcome outcome = await RunAsync("echo out; echo err >&2; exit 7");

        Assert.That(outcome.ExitCode, Is.EqualTo(7));
        Assert.That(outcome.Output, Does.Contain("out").And.Contain("err"));
    }

    [Test, Category("Unit")]
    public async Task RunAsync_FilesLeftBehind_AreDeleted() {
        ScriptOutcome outcome = await RunAsync("pwd; touch here /tmp/divoid-test-left /dev/shm/divoid-test-left");

        Assert.That(outcome.ExitCode, Is.EqualTo(0), outcome.Output);
        Assert.That(Directory.Exists(outcome.Output.Trim()), Is.False);
        Assert.That(File.Exists("/tmp/divoid-test-left"), Is.False);
        Assert.That(File.Exists("/dev/shm/divoid-test-left"), Is.False);
    }

    [Test, Category("Unit")]
    public async Task RunAsync_ChildrenLeftBehind_AreEnded() {
        ScriptOutcome outcome = await RunAsync("sleep 300 & setsid sleep 300 & echo started");

        Assert.That(outcome.ExitCode, Is.EqualTo(0), outcome.Output);
        Assert.That(outcome.Output, Does.Contain("started"));
        Assert.That(ScriptProcesses(), Is.Empty);
    }

    [Test, Category("Unit")]
    public async Task RunAsync_Hanging_IsEndedAtTheTimeLimit() {
        Stopwatch elapsed = Stopwatch.StartNew();

        ScriptOutcome outcome = await RunAsync("trap '' TERM INT HUP; echo waiting; sleep 300", seconds: 2);

        Assert.That(outcome.ExitCode, Is.Null);
        Assert.That(outcome.Output, Does.Contain("waiting").And.Contain("time limit"));
        Assert.That(elapsed.Elapsed, Is.LessThan(TimeSpan.FromSeconds(20)));
        Assert.That(ScriptProcesses(), Is.Empty);
    }

    [Test]
    public async Task RunAsync_EndlessOutput_IsCutAndEnded() {
        ScriptOutcome outcome = await RunAsync("yes endless", new ScriptLimits { OutputBytes = 1000 }, 2);

        Assert.That(outcome.Output, Does.StartWith("[output cut]").And.Contain("endless").And.Contain("time limit"));
        Assert.That(outcome.Output.Length, Is.LessThan(1200));
    }

    [Test]
    public async Task RunAsync_OneProcessGrowing_Fails() {
        ScriptOutcome outcome = await RunAsync("x=$(head -c 200000000 /dev/zero | tr '\\0' a); echo survived",
            new ScriptLimits { MemoryBytes = 48 * Megabyte });

        Assert.That(outcome.ExitCode, Is.Not.EqualTo(0), outcome.Output);
        Assert.That(outcome.Output, Does.Not.Contain("survived"));
    }

    [Test]
    public async Task RunAsync_ManyProcessesGrowing_IsEndedByTheMemoryLimit() {
        ScriptOutcome outcome = await RunAsync(
            "for i in 1 2 3 4 5 6; do bash -c 'x=$(head -c 15000000 /dev/zero | tr \"\\0\" a); sleep 30' & done; wait",
            new ScriptLimits { MemoryBytes = 48 * Megabyte });

        Assert.That(outcome.ExitCode, Is.Null, outcome.Output);
        Assert.That(outcome.Output, Does.Contain("memory limit"));
        Assert.That(ScriptProcesses(), Is.Empty);
    }

    [TestCase("")]
    [TestCase("for p in /proc/[0-9]*; do grep -qa 'read line' $p/cmdline 2>/dev/null && [ ${p#/proc/} != $$ ] && kill -9 ${p#/proc/}; done; ")]
    public async Task RunAsync_MemoryOutsideAnyProcess_IsEndedByTheContainerLimit(string before) {
        long? limit = ContainerMemory.Limit();
        if (limit == null)
            Assert.Ignore("Needs a container with a memory limit.");
        long reserve = limit!.Value - ContainerMemory.Held() - 40 * Megabyte;

        Stopwatch elapsed = Stopwatch.StartNew();

        ScriptOutcome outcome = await RunAsync(before + "head -c 60000000 /dev/zero > /dev/shm/divoid-test-crowd; sleep 30",
            new ScriptLimits { ReserveBytes = reserve }, 15);

        Assert.That(outcome.Output, Does.Contain("memory limit"));
        Assert.That(elapsed.Elapsed, Is.LessThan(TimeSpan.FromSeconds(8)));
        Assert.That(ScriptProcesses(), Is.Empty);
    }

    [TestCase("for i in $(seq 1 30); do head -c 4000000 /dev/zero > f$i; sleep 0.05; done; sleep 30")]
    [TestCase("for i in $(seq 1 30); do head -c 4000000 /dev/zero > /tmp/divoid-test-$i; sleep 0.05; done; sleep 30")]
    [TestCase("for i in $(seq 1 12); do head -c 4000000 /dev/zero > /dev/shm/divoid-test-$i; sleep 0.05; done; sleep 30")]
    public async Task RunAsync_FillingDisk_IsEndedByTheDiskSizeLimit(string text) {
        ScriptOutcome outcome = await RunAsync(text, new ScriptLimits { DiskBytes = 24 * Megabyte }, 15);

        Assert.That(outcome.ExitCode, Is.Null, outcome.Output);
        Assert.That(outcome.Output, Does.Contain("disk limit"));
    }

    [Test]
    public async Task RunAsync_ManyFiles_IsEndedByTheFileCountLimit() {
        ScriptOutcome outcome = await RunAsync("for i in $(seq 1 2000); do : > f$i; done; sleep 30",
            new ScriptLimits { DiskEntries = 500 }, 15);

        Assert.That(outcome.ExitCode, Is.Null, outcome.Output);
        Assert.That(outcome.Output, Does.Contain("disk limit"));
    }

    [Test, Category("Unit")]
    public async Task RunAsync_ProcessLimits_AreSetForEveryProcess() {
        ScriptOutcome outcome = await RunAsync("grep -E '^Max (data size|processes)' /proc/self/limits | tr -s ' '",
            new ScriptLimits { MemoryBytes = 20 * Megabyte, Processes = 30 });

        Assert.That(outcome.Output, Does.Contain($"Max data size {20 * Megabyte} {20 * Megabyte} ").And.Contain("Max processes 30 30 "));
    }

    [Test]
    public async Task RunAsync_LittleFreeInTheContainer_GivesTheRunOnlyThat() {
        long? limit = ContainerMemory.Limit();
        if (limit == null)
            Assert.Ignore("Needs a container with a memory limit.");
        long reserve = limit!.Value - ContainerMemory.Held() - 40 * Megabyte;

        ScriptOutcome outcome = await RunAsync("grep '^Max data size' /proc/self/limits | tr -s ' ' | cut -d' ' -f4",
            new ScriptLimits { ReserveBytes = reserve });

        Assert.That(long.Parse(outcome.Output.Trim()), Is.InRange(16 * Megabyte, 64 * Megabyte));
    }

    [Test]
    public async Task RunAsync_OneHugeFile_IsStoppedByTheFileSizeLimit() {
        ScriptOutcome outcome = await RunAsync("head -c 100000000 /dev/zero > huge; echo \"size=$(stat -c %s huge)\"",
            new ScriptLimits { DiskBytes = 8 * Megabyte });

        Assert.That(outcome.Output, Does.Not.Contain("size=100000000"));
    }

    [Test]
    public async Task RunAsync_ForkBomb_IsEndedAndLeavesNoProcess() {
        ScriptOutcome outcome = await RunAsync("b() { b | b & }; b; sleep 300", new ScriptLimits { Processes = 30 }, 3);

        Assert.That(outcome.ExitCode, Is.Null, outcome.Output);
        Assert.That(ScriptProcesses(), Is.Empty);
    }

    [TestCase("exit 1", false), Category("Unit")]
    [TestCase(": > \"$DIVOID_UNCONFIRMED\"; exit 1", true)]
    [TestCase(": > \"$DIVOID_UNCONFIRMED\"; exit 0", false)]
    [TestCase(": > \"$DIVOID_UNCONFIRMED\"; rm \"$DIVOID_UNCONFIRMED\"; exit 1", false)]
    public async Task RunAsync_ScriptEndingByItself_IsInterruptedWhenItFailsWithItsMarker(string text, bool interrupted) {
        ScriptOutcome outcome = await RunAsync(text);

        Assert.That(outcome.ExitCode, Is.Not.Null, outcome.Output);
        Assert.That(outcome.Interrupted, Is.EqualTo(interrupted), outcome.Output);
    }

    [TestCase("sleep 300", "time limit", false), Category("Unit")]
    [TestCase(": > \"$DIVOID_UNCONFIRMED\"; sleep 300", "time limit", true)]
    [TestCase(": > \"$DIVOID_UNCONFIRMED\"; for i in 1 2 3 4 5 6; do bash -c 'x=$(head -c 15000000 /dev/zero | tr \"\\0\" a); sleep 30' & done; wait",
        "memory limit", true)]
    [TestCase(": > \"$DIVOID_UNCONFIRMED\"; for i in 1 2; do head -c 16000000 /dev/zero > big$i; done; sleep 30", "disk limit", true)]
    public async Task RunAsync_EndedByALimit_IsInterruptedWithItsMarkerAlone(string text, string limit, bool interrupted) {
        ScriptOutcome outcome = await RunAsync(text,
            new ScriptLimits { MemoryBytes = 48 * Megabyte, DiskBytes = limit == "disk limit" ? 24 * Megabyte : 256 * Megabyte }, 5);

        Assert.That(outcome.Output, Does.Contain(limit));
        Assert.That(outcome.Interrupted, Is.EqualTo(interrupted), outcome.Output);
    }

    [Test, Category("Unit")]
    public async Task RunAsync_Cancelled_EndsTheScriptAsInterrupted() {
        using CancellationTokenSource stop = new(TimeSpan.FromSeconds(1));

        ScriptOutcome outcome = await new ProcessScriptRunner(new ScriptLimits())
            .RunAsync(new("sleep 300", [], TimeSpan.FromSeconds(60)), stop.Token);

        Assert.That(outcome.Interrupted, Is.True);
        Assert.That(outcome.Output, Does.Contain("DiVoid stopped"));
        Assert.That(ScriptProcesses(), Is.Empty);
    }
}
