namespace Backend.tests.Fixtures;

/// <summary>Counts application body reads while forwarding to the actual test-server request stream.</summary>
/// <param name="inner">The actual incoming request stream.</param>
/// <param name="read">The read observation callback.</param>
public sealed class TeamsApprovalReadStream(Stream inner, Action read) : Stream {
    /// <inheritdoc />
    public override bool CanRead => inner.CanRead;
    /// <inheritdoc />
    public override bool CanSeek => inner.CanSeek;
    /// <inheritdoc />
    public override bool CanWrite => inner.CanWrite;
    /// <inheritdoc />
    public override long Length => inner.Length;
    /// <inheritdoc />
    public override long Position { get => inner.Position; set => inner.Position = value; }
    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) { read(); return inner.Read(buffer, offset, count); }
    /// <inheritdoc />
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) {
        read(); return inner.ReadAsync(buffer, offset, count, cancellationToken);
    }
    /// <inheritdoc />
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) {
        read(); return inner.ReadAsync(buffer, cancellationToken);
    }
    /// <inheritdoc />
    public override void Flush() => inner.Flush();
    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
    /// <inheritdoc />
    public override void SetLength(long value) => inner.SetLength(value);
    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
}
