using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using Backend.Models.ScriptRequests;

namespace Backend.Services.ScriptRequests;

/// <summary>Runs a script as a child process of its own unprivileged user and watches what it uses.</summary>
/// <param name="limits">What a run may use.</param>
public sealed class ProcessScriptRunner(ScriptLimits limits) : IScriptRunner {
    const long MinimumMemoryBytes = 16L * 1024 * 1024;
    const int DiskCheckEvery = 4;
    static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(50);
    static readonly TimeSpan CrowdingInterval = TimeSpan.FromMilliseconds(2);
    static readonly string[] SharedFolders = ["/tmp", "/var/tmp", "/dev/shm", "/run/lock"];
    const string MountedSecrets = "/var/run/secrets";
    const string SearchPath = "/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin";
    const string CloneAndRun = "git init --quiet repository && cd repository && git remote add --no-tags origin \"$1\" && git fetch --quiet --filter=tree:0 origin && exec /bin/bash \"${@:2}\"";
    const string UnconfirmedVariable = "DIVOID_UNCONFIRMED";
    const string FilesVariable = "DIVOID_FILES";
    const UnixFileMode ReadableByAll = UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
    const UnixFileMode ListableByAll = ReadableByAll | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                                       UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
    const string CredentialHelper = "!f() { test \"$1\" = get && printf 'username=x-access-token\\npassword=%s\\n' \"$GITHUB_TOKEN\"; }; f";

    string Owner => limits.UserId.ToString(CultureInfo.InvariantCulture);

    string[] SwitchUser => [$"--reuid={Owner}", $"--regid={Owner}", "--clear-groups"];

    /// <inheritdoc />
    public bool CanSwitchUser() {
        if (!OperatingSystem.IsLinux())
            return false;

        try {
            using Process probe = Start(Confined(MinimumMemoryBytes, "/usr/bin/test", ["-x", "/bin/bash"]), "/");
            probe.WaitForExit();
            return probe.ExitCode == 0;
        } catch (Win32Exception) {
            return false;
        }
    }

    /// <inheritdoc />
    public bool ReadsMountedSecrets() {
        string[] files = Read(new("/usr/bin/find", ["-L", MountedSecrets, "-type", "f", "-print0"]))
            .Split('\0', StringSplitOptions.RemoveEmptyEntries);
        return files.Length > 0 &&
               Read(AsScriptUser(["/usr/bin/find", "-L", .. files, "-maxdepth", "0", "-readable", "-print", "-quit"])).Length > 0;
    }

    /// <inheritdoc />
    [UnsupportedOSPlatform("windows")]
    public async Task<ScriptOutcome> RunAsync(ScriptRun run, CancellationToken ct) {
        await EndAllAsync();

        long? containerLimit = ContainerMemory.Limit();
        long memory = containerLimit == null
            ? limits.MemoryBytes
            : Math.Min(limits.MemoryBytes, containerLimit.Value - ContainerMemory.Held() - limits.ReserveBytes);
        if (memory < MinimumMemoryBytes)
            return new(null, "[DiVoid did not start the script: not enough free memory]");

        DirectoryInfo folder = Directory.CreateTempSubdirectory("divoid-script-");
        try {
            File.SetUnixFileMode(folder.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                                                  UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
            string script = Path.Combine(folder.FullName, "script.sh");
            await File.WriteAllTextAsync(script, run.Text, ct);
            File.SetUnixFileMode(script, ReadableByAll);
            string files = run.Files == null ? null : await WriteFilesAsync(folder.FullName, run.Files, ct);
            string work = Path.Combine(folder.FullName, "work");
            await ExecuteAsync("/usr/bin/install", ["-d", "-o", Owner, "-g", Owner, "-m", "700", work]);

            return await WatchAsync(run, script, work, files, memory, containerLimit, ct);
        } finally {
            await EndAllAsync();
            await ExecuteAsync("/usr/bin/find", [.. SharedFolders, "-mindepth", "1", "-xdev", "-user", Owner, "-delete"]);
            await ExecuteAsync("/usr/bin/rm", ["-rf", "--", folder.FullName]);
        }
    }

    [UnsupportedOSPlatform("windows")]
    static async Task<string> WriteFilesAsync(string folder, ScriptFile[] files, CancellationToken ct) {
        string root = CreateListable(Path.Combine(folder, "files"));
        for (int index = 0; index < files.Length; index++) {
            string entry = CreateListable(Path.Combine(root, index.ToString(CultureInfo.InvariantCulture)));
            foreach ((string name, string text) in new[] { ("path", files[index].Path), ("old", files[index].OldText), ("new", files[index].NewText) }) {
                string file = Path.Combine(entry, name);
                await File.WriteAllTextAsync(file, text, ct);
                File.SetUnixFileMode(file, ReadableByAll);
            }
        }

        return root;
    }

    [UnsupportedOSPlatform("windows")]
    static string CreateListable(string path) {
        Directory.CreateDirectory(path);
        File.SetUnixFileMode(path, ListableByAll);
        return path;
    }

    async Task<ScriptOutcome> WatchAsync(ScriptRun run, string script, string work, string files, long memory, long? containerLimit,
        CancellationToken ct) {
        string[] folders = [.. SharedFolders, work];
        long bytesBefore = await DiskAsync(folders, "--block-size=1");
        long entriesBefore = await DiskAsync(folders, "--inodes");
        ScriptOutputTail output = new(limits.OutputBytes, run.Checkout?.Token);
        string unconfirmed = Path.Combine(work, "unconfirmed");
        Dictionary<string, string> variables = run.Checkout == null ? [] : Access(run.Checkout);
        variables[UnconfirmedVariable] = unconfirmed;
        if (files != null)
            variables[FilesVariable] = files;
        Stopwatch elapsed = Stopwatch.StartNew();
        using Process trigger = Launch(AsScriptUser("/bin/sh", "-c", "read line; kill -9 -1"), "/");
        using Process process = run.Checkout == null
            ? Start(Confined(memory, "/bin/bash", [script, .. run.Arguments]), work, variables)
            : Start(Confined(memory, "/bin/bash", ["-c", CloneAndRun, "bash", run.Checkout.Address, script, .. run.Arguments]), work, variables);
        Task printed = Task.WhenAll(output.ReadAsync(process.StandardOutput.BaseStream), output.ReadAsync(process.StandardError.BaseStream));
        using CancellationTokenSource watching = new();
        Task<bool> crowded = Task.Factory.StartNew(() => EndWhenCrowded(trigger, containerLimit, watching.Token), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);

        string cause = null;
        for (int tick = 1; cause == null && !process.HasExited; tick++) {
            await Task.WhenAny(process.WaitForExitAsync(CancellationToken.None), Task.Delay(Interval, CancellationToken.None));
            if (ct.IsCancellationRequested)
                cause = "DiVoid stopped";
            else if (elapsed.Elapsed >= run.TimeLimit)
                cause = "time limit";
            else if (crowded.IsCompletedSuccessfully && crowded.Result || ResidentBytes() > memory)
                cause = "memory limit";
            else if (tick % DiskCheckEvery == 0 && (await DiskAsync(folders, "--block-size=1") - bytesBefore > limits.DiskBytes ||
                                                    await DiskAsync(folders, "--inodes") - entriesBefore > limits.DiskEntries))
                cause = "disk limit";
        }

        if (cause != null)
            trigger.StandardInput.Close();
        await watching.CancelAsync();
        if (await crowded)
            cause = "memory limit";
        if (cause != null)
            process.Kill(true);
        await EndAllAsync();
        await process.WaitForExitAsync(CancellationToken.None);
        await Task.WhenAny(printed, Task.Delay(TimeSpan.FromSeconds(5), CancellationToken.None));

        return cause == null
            ? new(process.ExitCode, output.ToString(), process.ExitCode != 0 && File.Exists(unconfirmed))
            : new(null, $"{output}\n[DiVoid ended the script: {cause}]", ct.IsCancellationRequested || File.Exists(unconfirmed));
    }

    bool EndWhenCrowded(Process trigger, long? containerLimit, CancellationToken ct) {
        if (containerLimit == null)
            return false;

        while (!ct.IsCancellationRequested) {
            if (ContainerMemory.Held() > containerLimit - limits.ReserveBytes) {
                trigger.StandardInput.Close();
                return true;
            }

            Thread.Sleep(CrowdingInterval);
        }

        return false;
    }

    ProcessStartInfo Confined(long memory, string command, IEnumerable<string> arguments) {
        ProcessStartInfo start = new("/usr/bin/setpriv");
        string[] line = [
            .. SwitchUser, "--no-new-privs", "--inh-caps=-all", "--bounding-set=-all",
            "--", "/usr/bin/prlimit", $"--data={memory}", $"--fsize={limits.DiskBytes}", $"--nproc={limits.Processes}", "--nofile=256", "--core=0",
            "--", "/usr/bin/choom", "-n", "1000", "--", "/usr/bin/nice", "-n", "10", command, .. arguments
        ];
        foreach (string argument in line)
            start.ArgumentList.Add(argument);
        return start;
    }

    static string Read(ProcessStartInfo start) {
        using Process process = Start(start, "/");
        Task<string> error = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        error.Wait();
        process.WaitForExit();
        return output;
    }

    static Dictionary<string, string> Access(ScriptCheckout checkout) => new() {
        ["GITHUB_TOKEN"] = checkout.Token,
        ["GIT_TERMINAL_PROMPT"] = "0",
        ["GIT_CONFIG_COUNT"] = "1",
        ["GIT_CONFIG_KEY_0"] = $"credential.{new Uri(checkout.Address).GetLeftPart(UriPartial.Authority)}.helper",
        ["GIT_CONFIG_VALUE_0"] = CredentialHelper
    };

    static Process Start(ProcessStartInfo start, string folder, Dictionary<string, string> variables = null) {
        Process process = Launch(start, folder, variables);
        process.StandardInput.Close();
        return process;
    }

    static Process Launch(ProcessStartInfo start, string folder, Dictionary<string, string> variables = null) {
        start.WorkingDirectory = folder;
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.Environment.Clear();
        start.Environment["PATH"] = SearchPath;
        foreach ((string name, string value) in variables ?? [])
            start.Environment[name] = value;
        return Process.Start(start);
    }

    static async Task<string> ExecuteAsync(string command, IEnumerable<string> arguments) {
        ProcessStartInfo start = new(command);
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);
        using Process process = Start(start, "/");
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        await error;
        return await output;
    }

    ProcessStartInfo AsScriptUser(params string[] command) {
        ProcessStartInfo start = new("/usr/bin/setpriv");
        string[] line = [.. SwitchUser, "--", .. command];
        foreach (string argument in line)
            start.ArgumentList.Add(argument);
        return start;
    }

    async Task EndAllAsync() {
        using Process process = Start(AsScriptUser("/bin/sh", "-c", "kill -9 -1; /usr/bin/ipcrm --all"), "/");
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        await Task.WhenAll(output, error);
    }

    static async Task<long> DiskAsync(string[] folders, string unit) {
        string total = await ExecuteAsync("/usr/bin/du", ["--summarize", "--total", unit, "--", .. folders.Where(Directory.Exists)]);
        string line = total.TrimEnd('\n').Split('\n')[^1];
        return long.Parse(line.Split('\t')[0], CultureInfo.InvariantCulture);
    }

    long ResidentBytes() {
        string owned = $"Uid:\t{Owner}\t";
        return Directory.EnumerateDirectories("/proc")
            .Where(entry => int.TryParse(Path.GetFileName(entry), CultureInfo.InvariantCulture, out _))
            .Sum(entry => ResidentBytes(entry, owned));
    }

    static long ResidentBytes(string entry, string owned) {
        try {
            string[] status = File.ReadAllLines(Path.Combine(entry, "status"));
            string resident = status.FirstOrDefault(line => line.StartsWith("VmRSS:", StringComparison.Ordinal));
            return resident != null && status.Any(line => line.StartsWith(owned, StringComparison.Ordinal))
                ? long.Parse(resident.Split(' ', StringSplitOptions.RemoveEmptyEntries)[^2], CultureInfo.InvariantCulture) * 1024
                : 0;
        } catch (IOException) {
            return 0;
        }
    }
}
