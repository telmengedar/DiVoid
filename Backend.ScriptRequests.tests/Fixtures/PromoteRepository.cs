using System.Diagnostics;

namespace Backend.tests.Fixtures;

/// <summary>A repository with <c>master</c> and <c>main</c>, two further commits on <c>dev</c> and one commit on none of them.</summary>
public sealed class PromoteRepository {
    readonly string bare;
    readonly string work;

    PromoteRepository(string bare, string work) {
        this.bare = bare;
        this.work = work;
    }

    /// <summary>The commit <c>master</c> and <c>main</c> start at.</summary>
    public string Released { get; private set; } = "";

    /// <summary>The first commit of <c>dev</c> which is not on <c>master</c>.</summary>
    public string Next { get; private set; } = "";

    /// <summary>The newest commit of <c>dev</c>.</summary>
    public string Last { get; private set; } = "";

    /// <summary>A commit of another branch.</summary>
    public string Foreign { get; private set; } = "";

    /// <summary>Creates the repository a stand-in serves.</summary>
    /// <param name="root">The folder of the stand-in.</param>
    /// <returns>The repository.</returns>
    public static PromoteRepository Create(string root) {
        PromoteRepository repository = new(Path.Combine(root, GitHubStandIn.Repository + ".git"), Path.Combine(root, "work"));
        Git(root, "init", "--quiet", "--bare", "--initial-branch=master", repository.bare);
        Git(repository.bare, "config", "uploadpack.allowFilter", "true");
        Git(repository.bare, "config", "uploadpack.allowAnySHA1InWant", "true");
        Git(root, "clone", "--quiet", repository.bare, repository.work);
        repository.Released = repository.Commit("Initial state");
        repository.Push("master");
        repository.Push("master:main");
        Git(repository.work, "checkout", "--quiet", "-b", "dev");
        repository.Next = repository.Commit("Add the login");
        repository.Last = repository.Commit("Add the export");
        repository.Push("dev");
        Git(repository.work, "checkout", "--quiet", "-b", "feature", "master");
        repository.Foreign = repository.Commit("Try something");
        repository.Push("feature");
        return repository;
    }

    /// <summary>Puts a commit on <c>master</c> which <c>dev</c> does not have.</summary>
    /// <returns>The commit.</returns>
    public string Hotfix() {
        Git(work, "checkout", "--quiet", "master");
        string commit = Commit("Fix in a hurry");
        Push("master");
        return commit;
    }

    /// <summary>Creates a ref in the served repository.</summary>
    /// <param name="name">The full name of the ref.</param>
    /// <param name="commit">What it points to.</param>
    public void SetRef(string name, string commit) => Git(bare, "update-ref", name, commit);

    /// <summary>Creates a branch and makes it the one a clone starts with.</summary>
    /// <param name="branch">The branch.</param>
    /// <param name="commit">What it points to.</param>
    public void SetDefaultBranch(string branch, string commit) {
        SetRef("refs/heads/" + branch, commit);
        Git(bare, "symbolic-ref", "HEAD", "refs/heads/" + branch);
    }

    /// <summary>Makes the served repository decline every push.</summary>
    public void DeclinePushes() {
        string hook = Path.Combine(bare, "hooks", "pre-receive");
        File.WriteAllText(hook, "#!/bin/sh\nexit 1\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserExecute);
    }

    /// <summary>Creates an annotated tag.</summary>
    /// <param name="commit">The tagged commit.</param>
    /// <returns>The id of the tag object.</returns>
    public string Annotate(string commit) {
        Git(bare, "tag", "-a", "annotated", "-m", "tagged", commit);
        return Git(bare, "rev-parse", "refs/tags/annotated");
    }

    /// <summary>The commit a branch of the served repository is at.</summary>
    /// <param name="branch">The branch.</param>
    /// <returns>The commit.</returns>
    public string Head(string branch) => Git(bare, "rev-parse", "refs/heads/" + branch);

    static string Git(string folder, params string[] arguments) {
        ProcessStartInfo start = new("git") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in (string[])["-c", "user.name=Test", "-c", "user.email=test@example.org", .. arguments])
            start.ArgumentList.Add(argument);
        using Process process = Process.Start(start)!;
        Task<string> error = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.That(process.ExitCode, Is.EqualTo(0), error.GetAwaiter().GetResult());
        return output.Trim();
    }

    string Commit(string message) {
        File.WriteAllText(Path.Combine(work, "state.txt"), message);
        Git(work, "add", "state.txt");
        Git(work, "commit", "--quiet", "-m", message);
        return Git(work, "rev-parse", "HEAD");
    }

    void Push(string branch) => Git(work, "push", "--quiet", "origin", branch);
}
