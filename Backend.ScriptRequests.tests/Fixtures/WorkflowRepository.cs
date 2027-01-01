using System.Diagnostics;
using System.Text;

namespace Backend.tests.Fixtures;

/// <summary>A repository with two workflows and other files on <c>master</c>, and <c>dev</c> one commit ahead unless left out.</summary>
public sealed class WorkflowRepository {
    /// <summary>The first workflow.</summary>
    public const string Ci = ".github/workflows/ci.yml";

    /// <summary>The second workflow, executable.</summary>
    public const string Old = ".github/workflows/old.yml";

    /// <summary>The text of the first workflow.</summary>
    public const string CiText = "on: push\njobs: {}\n";

    /// <summary>The text of the second workflow.</summary>
    public const string OldText = "on: delete\n";

    readonly string bare;
    readonly string work;

    WorkflowRepository(string bare, string work) {
        this.bare = bare;
        this.work = work;
    }

    /// <summary>Creates the repository a stand-in serves.</summary>
    /// <param name="root">The folder of the stand-in.</param>
    /// <param name="dev">Whether the repository has a branch <c>dev</c>.</param>
    /// <returns>The repository.</returns>
    public static WorkflowRepository Create(string root, bool dev = true) {
        WorkflowRepository repository = new(Path.Combine(root, GitHubStandIn.Repository + ".git"), Path.Combine(root, "work"));
        Git(root, "init", "--quiet", "--bare", "--initial-branch=master", repository.bare);
        Git(repository.bare, "config", "uploadpack.allowFilter", "true");
        Git(repository.bare, "config", "uploadpack.allowAnySHA1InWant", "true");
        Git(root, "clone", "--quiet", repository.bare, repository.work);
        repository.Write(Ci, CiText);
        repository.Write(Old, OldText);
        repository.Write(".github/dependabot.yml", "version: 2\n");
        repository.Write("src/deep/code.txt", "code\n");
        repository.Write("readme \"odd\"\n\tname", "odd\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(Path.Combine(repository.work, Old), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Git(repository.work, "add", "--all");
        Git(repository.work, "commit", "--quiet", "-m", "Initial state");
        Git(repository.work, "push", "--quiet", "origin", "master");
        if (dev) {
            Git(repository.work, "checkout", "--quiet", "-b", "dev");
            repository.Change("dev", "src/next.txt", "next\n");
        }

        return repository;
    }

    /// <summary>The mode of a file of a branch.</summary>
    /// <param name="branch">The branch.</param>
    /// <param name="path">The file.</param>
    /// <returns>The mode as git writes it.</returns>
    public string Mode(string branch, string path) => Git(bare, "ls-tree", "refs/heads/" + branch, path).Split(' ')[0];

    /// <summary>Makes the served repository decline every push.</summary>
    public void DeclinePushes() {
        string hook = Path.Combine(bare, "hooks", "pre-receive");
        File.WriteAllText(hook, "#!/bin/sh\nexit 1\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserExecute);
    }

    /// <summary>Commits a file to a branch and serves it.</summary>
    /// <param name="branch">The branch, created from the current one when new.</param>
    /// <param name="path">The file.</param>
    /// <param name="text">Its text.</param>
    public void Change(string branch, string path, string text) {
        Git(work, "checkout", "--quiet", "-B", branch);
        Write(path, text);
        Git(work, "add", "--all");
        Git(work, "commit", "--quiet", "-m", "Change " + path);
        Git(work, "push", "--quiet", "origin", branch);
    }

    /// <summary>Commits a symbolic link to a branch in place of whatever is there.</summary>
    /// <param name="branch">The branch.</param>
    /// <param name="path">The link.</param>
    /// <param name="target">What it points to.</param>
    public void Link(string branch, string path, string target) {
        Git(work, "checkout", "--quiet", branch);
        Git(work, "rm", "--quiet", "-r", "--ignore-unmatch", path);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(work, path))!);
        File.CreateSymbolicLink(Path.Combine(work, path), target);
        Git(work, "add", "--all");
        Git(work, "commit", "--quiet", "-m", "Link " + path);
        Git(work, "push", "--quiet", "origin", branch);
    }

    /// <summary>The commit a branch of the served repository is at.</summary>
    /// <param name="branch">The branch.</param>
    /// <returns>The commit.</returns>
    public string Head(string branch) => Git(bare, "rev-parse", "refs/heads/" + branch).Trim();

    /// <summary>Whether the served repository has a branch.</summary>
    /// <param name="branch">The branch.</param>
    /// <returns>True when it has.</returns>
    public bool Has(string branch) => Git(bare, "for-each-ref", "refs/heads/" + branch).Length > 0;

    /// <summary>The first parent of a commit.</summary>
    /// <param name="commit">The commit or branch.</param>
    /// <returns>The parent.</returns>
    public string Parent(string commit) => Git(bare, "rev-parse", commit + "^").Trim();

    /// <summary>The text of a file of a branch, byte for byte as UTF-8.</summary>
    /// <param name="branch">The branch.</param>
    /// <param name="path">The file.</param>
    /// <returns>The text.</returns>
    public string Read(string branch, string path) => Git(bare, "cat-file", "blob", $"refs/heads/{branch}:{path}");

    /// <summary>What a commit changes against its parent, one line per path with its status and new mode.</summary>
    /// <param name="branch">The branch.</param>
    /// <returns>The changes.</returns>
    public string[] Changes(string branch) => Git(bare, "diff-tree", "-r", "--no-renames", "--no-commit-id", "refs/heads/" + branch)
        .Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Select(line => line.Split([' ', '\t'], 6))
        .Select(parts => $"{parts[4]} {parts[1]} {parts[5]}")
        .ToArray();

    /// <summary>Author and message of the newest commit of a branch.</summary>
    /// <param name="branch">The branch.</param>
    /// <returns>Name, address and message.</returns>
    public string Commit(string branch) => Git(bare, "log", "-1", "--format=%an <%ae>%n%B", "refs/heads/" + branch);

    static string Git(string folder, params string[] arguments) {
        ProcessStartInfo start = new("git") {
            WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = new UTF8Encoding(false)
        };
        foreach (string argument in (string[])["-c", "user.name=Test", "-c", "user.email=test@example.org", "-c", "core.autocrlf=false", .. arguments])
            start.ArgumentList.Add(argument);
        using Process process = Process.Start(start)!;
        Task<string> error = process.StandardError.ReadToEndAsync();
        using MemoryStream output = new();
        process.StandardOutput.BaseStream.CopyTo(output);
        process.WaitForExit();
        Assert.That(process.ExitCode, Is.EqualTo(0), error.GetAwaiter().GetResult());
        return Encoding.UTF8.GetString(output.ToArray());
    }

    void Write(string path, string text) {
        string file = Path.Combine(work, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }
}
