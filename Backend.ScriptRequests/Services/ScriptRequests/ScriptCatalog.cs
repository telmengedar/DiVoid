using System.Text.RegularExpressions;
using Backend.Models.ScriptRequests;
using Pooshit.Json;

namespace Backend.Services.ScriptRequests;

/// <summary>The known scripts of a directory: <c>name.sh</c> with its declaration <c>name.json</c>.</summary>
/// <param name="directory">The directory holding the scripts.</param>
public sealed class ScriptCatalog(string directory) {

    /// <summary>Whether a script of that name is offered.</summary>
    /// <param name="name">The name.</param>
    /// <returns>True when it is.</returns>
    public bool Knows(string name) => name != null && Regex.IsMatch(name, @"^[a-z0-9][a-z0-9-]*\z") &&
                                      File.Exists(Path.Combine(directory, name + ".sh")) && File.Exists(Path.Combine(directory, name + ".json"));

    /// <summary>Finds a script which is offered.</summary>
    /// <param name="name">The name of the script.</param>
    /// <returns>The script, null when it is unknown.</returns>
    public async Task<KnownScript> FindAsync(string name) {
        if (!Knows(name))
            return null;

        string script = Path.Combine(directory, name + ".sh");
        string declaration = Path.Combine(directory, name + ".json");

        string written = await File.ReadAllTextAsync(declaration);
        ScriptDeclaration checks = Json.Read<ScriptDeclaration>(written);
        return new KnownScript(await File.ReadAllTextAsync(script), written, checks);
    }

    /// <summary>Whether a script of that name is offered with exactly this text and declaration.</summary>
    /// <param name="name">The name of the script.</param>
    /// <param name="text">The script text.</param>
    /// <param name="declaration">The declaration as written.</param>
    /// <returns>True when both are those of the offered script.</returns>
    public async Task<bool> OffersAsync(string name, string text, string declaration) {
        KnownScript script = await FindAsync(name);
        return script != null && script.Text == text && script.Declaration == declaration;
    }
}
