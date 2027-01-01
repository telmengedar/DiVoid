using System.Text.RegularExpressions;
using Backend.Models.ScriptRequests;

namespace Backend.Services.ScriptRequests;

/// <summary>Calculates what the two texts of a file differ in.</summary>
public static partial class ScriptDifference {
    const long MaximumCells = 4_000_000;

    /// <summary>The difference a file of a request makes.</summary>
    /// <param name="file">The file with both texts.</param>
    /// <returns>Every line of both texts in order.</returns>
    public static ScriptFileDifference Of(ScriptFile file) => new() {
        Path = file.Path,
        Change = file.OldText.Length == 0 ? ScriptFileChange.Added
            : file.NewText.Length == 0 ? ScriptFileChange.Deleted : ScriptFileChange.Changed,
        Lines = Compare(Split(file.OldText), Split(file.NewText)).ToArray()
    };

    static string[] Split(string text) => Line().Matches(text).Select(match => match.Value).ToArray();

    static IEnumerable<ScriptDifferenceLine> Compare(string[] before, string[] after) {
        int head = 0;
        while (head < before.Length && head < after.Length && before[head] == after[head])
            head++;
        int tail = 0;
        while (tail < before.Length - head && tail < after.Length - head && before[^(tail + 1)] == after[^(tail + 1)])
            tail++;

        return before.Take(head).Select(line => Read(ScriptLineKind.Same, line))
            .Concat(Between(before[head..^tail], after[head..^tail]))
            .Concat(before.TakeLast(tail).Select(line => Read(ScriptLineKind.Same, line)));
    }

    static IEnumerable<ScriptDifferenceLine> Between(string[] before, string[] after) {
        bool compared = (long)before.Length * after.Length <= MaximumCells;
        int[,] common = compared ? Common(before, after) : null;

        int old = 0, next = 0;
        while (old < before.Length || next < after.Length) {
            if (compared && old < before.Length && next < after.Length && before[old] == after[next]) {
                yield return Read(ScriptLineKind.Same, before[old]);
                old++;
                next++;
            } else if (old < before.Length && (next == after.Length || !compared || common[old + 1, next] >= common[old, next + 1])) {
                yield return Read(ScriptLineKind.Removed, before[old++]);
            } else {
                yield return Read(ScriptLineKind.Added, after[next++]);
            }
        }
    }

    static int[,] Common(string[] before, string[] after) {
        int[,] common = new int[before.Length + 1, after.Length + 1];
        for (int old = before.Length - 1; old >= 0; old--)
            for (int next = after.Length - 1; next >= 0; next--)
                common[old, next] = before[old] == after[next]
                    ? common[old + 1, next + 1] + 1
                    : Math.Max(common[old + 1, next], common[old, next + 1]);
        return common;
    }

    static ScriptDifferenceLine Read(ScriptLineKind kind, string line) => new() {
        Kind = kind,
        Text = line.EndsWith('\n') ? line[..^1] : line,
        NoNewline = !line.EndsWith('\n')
    };

    [GeneratedRegex("[^\n]*\n|[^\n]+")]
    private static partial Regex Line();
}
