namespace Backend.Services.Teams;

/// <summary>Replays a bounded observed prefix before the untouched native response remainder.</summary>
sealed class TeamsResponseStream(byte[] prefix, Stream remainder, HttpContent owner) : Stream {
    int offset;

    /// <inheritdoc />
    public override bool CanRead => true;

    /// <inheritdoc />
    public override bool CanSeek => false;

    /// <inheritdoc />
    public override bool CanWrite => false;

    /// <inheritdoc />
    public override long Length => throw new NotSupportedException();

    /// <inheritdoc />
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    /// <inheritdoc />
    public override void Flush() => throw new NotSupportedException();

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <inheritdoc />
    public override int Read(byte[] buffer, int destinationOffset, int count) {
        if (offset >= prefix.Length)
            return remainder.Read(buffer, destinationOffset, count);
        int copied = Math.Min(count, prefix.Length - offset);
        prefix.AsSpan(offset, copied).CopyTo(buffer.AsSpan(destinationOffset));
        offset += copied;
        return copied;
    }

    /// <inheritdoc />
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) {
        if (offset >= prefix.Length)
            return await remainder.ReadAsync(buffer, cancellationToken);
        int copied = Math.Min(buffer.Length, prefix.Length - offset);
        prefix.AsMemory(offset, copied).CopyTo(buffer);
        offset += copied;
        return copied;
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing) {
        if (disposing)
            owner.Dispose();
        base.Dispose(disposing);
    }
}
