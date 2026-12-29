using System.Text.RegularExpressions;
using Backend.Models.ScriptRequests;
using Pooshit.Json;

namespace Backend.Services.ScriptRequests;

/// <summary>The known scripts of a directory: <c>name.sh</c> with its declaration <c>name.json</c>.</summary>
/// <param name="directory">The directory holding the scripts.</param>
public sealed class ScriptCatalog(string directory) {

    /// <summary>Finds a script which is offered.</summary>
    /// <param name="name">The name of the script.</param>
    /// <returns>The script, null when it is unknown or needs a GitHub token.</returns>
    public async Task<KnownScript> FindAsync(string name) {
        if (name == null || !Regex.IsMatch(name, @"^[a-z0-9][a-z0-9-]*\z"))
            return null;

        string script = Path.Combine(directory, name + ".sh");
        string declaration = Path.Combine(directory, name + ".json");
        if (!File.Exists(script) || !File.Exists(declaration))
            return null;

        string written = await File.ReadAllTextAsync(declaration);
        ScriptDeclaration checks = Json.Read<ScriptDeclaration>(written);
        return checks.GithubToken ? null : new KnownScript(await File.ReadAllTextAsync(script), written, checks);
    }
}
