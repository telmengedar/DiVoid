namespace Backend.tests.Fixtures;

/// <summary>A bounded-memory fixture for exact large-file and interrupted read outcomes.</summary>
/// <param name="length">The generated source byte length.</param>
/// <param name="failAt">The byte position that interrupts reads.</param>
/// <param name="firstRead">The optional first-read observer.</param>
public sealed class TeamsGeneratedStream(long length, long failAt = long.MaxValue, Action? firstRead = null) : Stream {
    long position;

    /// <inheritdoc />
    public override bool CanRead => true;

    /// <inheritdoc />
    public override bool CanSeek => false;

    /// <inheritdoc />
    public override bool CanWrite => false;

    /// <inheritdoc />
    public override long Length => throw new NotSupportedException();

    /// <inheritdoc />
    public override long Position { get => position; set => throw new NotSupportedException(); }

    /// <inheritdoc />
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) {
        ct.ThrowIfCancellationRequested();
        if (position == 0) firstRead?.Invoke();
        if (position >= failAt) throw new IOException("synthetic interrupted source");
        int count = (int)Math.Min(buffer.Length, length - position);
        buffer.Span[..count].Fill(0x5a);
        position += count;
        return ValueTask.FromResult(count);
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).Result;

    /// <inheritdoc />
    public override void Flush() => throw new NotSupportedException();

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
