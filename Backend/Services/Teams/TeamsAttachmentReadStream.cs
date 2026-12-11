using Backend.Models.Messages;
using Pooshit.Ocelot.Entities;

namespace Backend.Services.Teams;

/// <summary>Reads only complete captured chunks, keeping at most one chunk in memory.</summary>
public sealed class TeamsAttachmentReadStream : Stream {
    readonly long length;

    readonly int chunkCount;

    readonly Func<int, Task<byte[]>> load;

    readonly Func<Task> authorize;

    /// <summary>Creates an inbound owner-authorized reader.</summary>
    /// <param name="database">The private chunk store.</param>
    /// <param name="capture">The immutable completed inbound capture.</param>
    /// <param name="authorize">The original observation authority check.</param>
    public TeamsAttachmentReadStream(IEntityManager database, TeamsAttachmentCapture capture, Func<Task> authorize)
        : this(capture.Size.Value, capture.ChunkCount, async ordinal => {
            string key = $"{capture.Key}:{capture.AttemptId}:{ordinal}";
            return (await database.Load<TeamsAttachmentChunk>().Where(row => row.Key == key).ExecuteEntityAsync())?.Bytes;
        }, authorize) { }

    /// <summary>Creates a bounded reader over immutable chunks under an independently authorized owner.</summary>
    /// <param name="length">The complete measured byte length.</param>
    /// <param name="chunkCount">The complete immutable chunk count.</param>
    /// <param name="load">The independently owned chunk loader.</param>
    /// <param name="authorize">The original owner authority check.</param>
    internal TeamsAttachmentReadStream(long length, int chunkCount, Func<int, Task<byte[]>> load, Func<Task> authorize) {
        this.length = length;
        this.chunkCount = chunkCount;
        this.load = load;
        this.authorize = authorize;
    }

    byte[] chunk;

    int ordinal;

    int offset;

    long position;

    bool disposed;

    /// <inheritdoc />
    public override bool CanRead => !disposed;

    /// <inheritdoc />
    public override bool CanSeek => false;

    /// <inheritdoc />
    public override bool CanWrite => false;

    /// <inheritdoc />
    public override long Length => length;

    /// <inheritdoc />
    public override long Position { get => position; set => throw new NotSupportedException(); }

    /// <inheritdoc />
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (buffer.Length == 0) return 0;
        if (position == Length) return 0;
        if (chunk == null || offset == chunk.Length) {
            await authorize();
            if (ordinal >= chunkCount) throw new IOException("Captured attachment is incomplete.");
            chunk = await load(ordinal++) ?? throw new IOException("Captured attachment is unavailable.");
            offset = 0;
        }
        int count = Math.Min(buffer.Length, chunk.Length - offset);
        if (count == 0 || count > Length - position) throw new IOException("Captured attachment length mismatch.");
        chunk.AsMemory(offset, count).CopyTo(buffer);
        offset += count;
        position += count;
        return count;
    }

    /// <inheritdoc />
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <inheritdoc />
    protected override void Dispose(bool disposing) { disposed = true; chunk = null; base.Dispose(disposing); }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void Flush() => throw new NotSupportedException();

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
