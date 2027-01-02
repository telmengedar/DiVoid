namespace Backend.Services.Imports;

/// <summary>
/// findings of a check, collected by kind and refused together
/// </summary>
class PackageProblems {
    const int Named = 20;

    readonly Dictionary<string, List<string>> findings = [];

    /// <summary>
    /// notes one finding
    /// </summary>
    /// <param name="kind">code of the rule which is broken</param>
    /// <param name="subject">id or position of what breaks it, never a name or text of a node</param>
    internal void Add(string kind, object subject) {
        if (!findings.TryGetValue(kind, out List<string> subjects))
            findings[kind] = subjects = [];
        subjects.Add(subject.ToString());
    }

    /// <summary>
    /// refuses if anything was noted
    /// </summary>
    /// <exception cref="ArgumentException">names every kind with at most 20 subjects and their total</exception>
    internal void Refuse() {
        if (findings.Count > 0)
            throw new ArgumentException(string.Join("; ", findings.Select(f => $"{f.Key}: {string.Join(", ", f.Value.Take(Named))} (total {f.Value.Count})")));
    }
}
