using System.Text;
using System.Text.RegularExpressions;
using Backend.Models.ScriptRequests;

namespace Backend.Services.ScriptRequests;

/// <summary>The rules for the workflow files of a request.</summary>
public static partial class ScriptFilesCheck {
    const int MaximumFiles = 5;
    const int MaximumBytes = 60 * 1024;
    const int MaximumLines = 1500;
    static readonly UTF8Encoding Strict = new(false, true);

    /// <summary>Refuses files which are not allowed.</summary>
    /// <param name="files">The files of a request.</param>
    public static void Require(ScriptFile[] files) {
        if (files == null || files.Length is 0 or > MaximumFiles || files.Any(file => file == null))
            throw new ArgumentException($"A workflow change takes 1 to {MaximumFiles} files");

        HashSet<string> paths = [];
        foreach (ScriptFile file in files) {
            if (file.Path == null || !WorkflowPath().IsMatch(file.Path))
                throw new ArgumentException("A path names a .yml or .yaml file directly in .github/workflows/, with letters, digits, '.', '_' and '-' only");
            if (!paths.Add(file.Path))
                throw new ArgumentException($"'{file.Path}' is named twice");
            Require(file.OldText, file.Path);
            Require(file.NewText, file.Path);
            if (file.OldText == file.NewText)
                throw new ArgumentException($"'{file.Path}' is not changed");
        }
    }

    static void Require(string text, string path) {
        if (text == null)
            throw new ArgumentException($"'{path}' needs both texts, an empty one for a new or a deleted file");
        if (text.Any(c => char.IsControl(c) && c is not ('\t' or '\n' or '\r')))
            throw new ArgumentException($"A text of '{path}' holds a control character other than tab and line break");
        if (Strict.GetByteCount(text) > MaximumBytes)
            throw new ArgumentException($"A text of '{path}' exceeds {MaximumBytes} bytes");
        if (text.AsSpan().Count('\n') + (text.Length > 0 && text[^1] != '\n' ? 1 : 0) > MaximumLines)
            throw new ArgumentException($"A text of '{path}' exceeds {MaximumLines} lines");
    }

    [GeneratedRegex(@"^\.github/workflows/[A-Za-z0-9_][A-Za-z0-9._-]{0,99}\.(yml|yaml)\z")]
    private static partial Regex WorkflowPath();
}
