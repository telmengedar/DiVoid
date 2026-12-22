using Microsoft.Data.Sqlite;

namespace Backend.tests.Fixtures;

/// <summary>
/// runs a CLI entry point in this process against a throwaway SQLite database and captures what it writes; process-wide state is restored afterwards
/// </summary>
public static class CliInProcess {

    /// <summary>
    /// runs the entry point with the database settings in the environment and the output and error streams captured
    /// </summary>
    /// <param name="run">entry point to run, returns the exit code</param>
    /// <param name="environment">environment variables set in addition to the SQLite database settings, overriding them</param>
    /// <returns>exit code and everything written to the output and error streams</returns>
    public static async Task<CliResult> RunAsync(Func<Task<int>> run, params (string Name, string Value)[] environment) {
        string database = Path.Combine(Path.GetTempPath(), $"cli-inprocess-{Guid.NewGuid():N}.db3");
        (string Name, string Value)[] settings = [("Database__Type", "Sqlite"), ("Database__Source", database), .. environment];
        string?[] originals = settings.Select(s => Environment.GetEnvironmentVariable(s.Name)).ToArray();
        int originalExitCode = Environment.ExitCode;
        TextWriter originalOut = Console.Out;
        TextWriter originalError = Console.Error;
        StringWriter output = new();
        StringWriter error = new();

        foreach ((string name, string value) in settings)
            Environment.SetEnvironmentVariable(name, value);
        Console.SetOut(output);
        Console.SetError(error);
        try {
            int exitCode = await run();
            return new CliResult(exitCode, output.ToString(), error.ToString());
        } finally {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
            for (int i = 0; i < settings.Length; i++)
                Environment.SetEnvironmentVariable(settings[i].Name, originals[i]);
            Environment.ExitCode = originalExitCode;
            GC.Collect();
            GC.WaitForPendingFinalizers();
            SqliteConnection.ClearAllPools();
            File.Delete(database);
        }
    }
}
