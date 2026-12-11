using System.Security.Cryptography;

namespace Backend.Services.Teams;

/// <summary>Measures exact bounded streams without publishing partial owner-specific chunks.</summary>
internal static class TeamsPrivateChunkWriter {
    /// <summary>Streams bounded chunks while measuring size and SHA256 before publication.</summary>
    /// <param name="source">The untrusted byte stream.</param>
    /// <param name="maximum">The local measured byte ceiling.</param>
    /// <param name="declared">The optional exact declared size.</param>
    /// <param name="expectedHash">The optional immutable digest.</param>
    /// <param name="write">The attempt-owned isolated chunk sink.</param>
    /// <param name="ct">The whole-attempt cancellation budget.</param>
    /// <returns>The complete measured length, digest and chunk count.</returns>
    internal static async Task<(long size, string digest, int chunks)> CopyAsync(Stream source, long maximum, long? declared,
        string expectedHash, Func<int, byte[], CancellationToken, Task> write, CancellationToken ct) {
        if (declared > maximum) throw new InvalidDataException("size-limit");
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] chunk = new byte[TeamsAttachmentCaptureService.ChunkBytes];
        int filled = 0, ordinal = 0;
        long measured = 0;
        while (true) {
            int read = await source.ReadAsync(chunk.AsMemory(filled, Math.Min(65536, chunk.Length - filled)), ct);
            if (read == 0) break;
            measured += read;
            if (measured > maximum || declared.HasValue && measured > declared) throw new InvalidDataException("size-limit");
            hash.AppendData(chunk, filled, read); filled += read;
            if (filled == chunk.Length) {
                if (write != null) await write(ordinal, chunk, ct);
                ++ordinal; filled = 0; chunk = new byte[TeamsAttachmentCaptureService.ChunkBytes];
            }
        }
        if (declared.HasValue && measured != declared) throw new InvalidDataException("length-mismatch");
        if (filled > 0) { if (write != null) await write(ordinal, chunk[..filled], ct); ++ordinal; }
        string digest = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        if (expectedHash != null && digest != expectedHash) throw new InvalidDataException("hash-mismatch");
        ct.ThrowIfCancellationRequested();
        return (measured, digest, ordinal);
    }
}
