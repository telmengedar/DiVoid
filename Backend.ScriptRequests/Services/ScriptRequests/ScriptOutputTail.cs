using System.Text;

namespace Backend.Services.ScriptRequests;

/// <summary>Keeps the end of what a script prints.</summary>
/// <param name="capacity">The number of bytes kept.</param>
/// <param name="secret">What never shows in the text, null without one.</param>
public sealed class ScriptOutputTail(int capacity, string secret = null) {
    readonly byte[] masked = Encoding.UTF8.GetBytes(secret ?? "");
    readonly byte[] kept = new byte[capacity + Encoding.UTF8.GetByteCount(secret ?? "")];
    long written;

    /// <summary>Reads a stream to its end.</summary>
    /// <param name="source">The stream.</param>
    /// <returns>Task to await.</returns>
    public async Task ReadAsync(Stream source) {
        byte[] chunk = new byte[4096];
        int read;
        while ((read = await source.ReadAsync(chunk)) > 0)
            lock (kept)
                for (int index = 0; index < read; index++)
                    kept[written++ % kept.Length] = chunk[index];
    }

    /// <summary>The kept end as text which every database stores.</summary>
    /// <returns>The text, control characters replaced and the secret masked.</returns>
    public override string ToString() {
        byte[] ordered;
        bool cut;
        lock (kept) {
            int length = (int)Math.Min(written, kept.Length);
            cut = written > capacity;
            ordered = new byte[length];
            for (int index = 0; index < length; index++)
                ordered[index] = kept[(written - length + index) % kept.Length];
        }

        for (int found; masked.Length > 0 && (found = ordered.AsSpan().IndexOf(masked)) >= 0;)
            ordered.AsSpan(found, masked.Length).Fill((byte)'*');

        int start = Math.Max(0, ordered.Length - capacity);
        string printable = new(Encoding.UTF8.GetString(ordered.AsSpan(start)).Select(c => char.IsControl(c) && c != '\n' && c != '\t' ? '?' : c).ToArray());
        return cut ? "[output cut]\n" + printable : printable;
    }
}
