using Pooshit.Json;

namespace Backend.tests.Fixtures;

/// <summary>
/// reads values of the report the import command prints
/// </summary>
public static class PrintedReport {

    /// <summary>
    /// value at a path of property names
    /// </summary>
    /// <param name="result">run of the command</param>
    /// <param name="path">property names from the outermost</param>
    /// <returns>the value, objects as dictionaries and lists as arrays</returns>
    public static object? At(CliResult result, params string[] path) {
        object? value = Json.Read<Dictionary<string, object>>(result.StdOut);
        foreach (string property in path)
            value = ((Dictionary<string, object>)value!)[property];
        return value;
    }
}
