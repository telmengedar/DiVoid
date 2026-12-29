using Backend.Extensions;
using Backend.Services.Settings;

namespace Backend.Services.ScriptRequests;

/// <summary>The setting naming the repositories a script request may name; unset allows none.</summary>
public sealed class ScriptRepositoriesSetting : Setting<string[]> {
    /// <inheritdoc />
    public override string Name => "script-requests.repositories";

    /// <inheritdoc />
    public override string Description => "The repositories a script request may name: a list of owner/name.";

    /// <inheritdoc />
    protected override string[] Parse(object value) {
        if (value is not object[] given ||
            !given.All(item => item is string repository && !repository.HasBlankControlOrFormat() &&
                               repository.Split('/') is [{ Length: > 0 }, { Length: > 0 }]))
            throw new ArgumentException("The value must be a list of repositories as owner/name.");

        string[] repositories = given.Cast<string>().ToArray();
        if (repositories.Distinct(StringComparer.Ordinal).Count() != repositories.Length)
            throw new ArgumentException("The list names a repository more than once.");

        return repositories;
    }

    /// <inheritdoc />
    protected override Task Verify(string[] value) => Task.CompletedTask;
}
