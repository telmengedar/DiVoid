using Microsoft.AspNetCore.WebUtilities;

namespace Backend.Services.Teams;

/// <summary>Validates the end of the multipart envelope before file EOF can publish bytes.</summary>
/// <param name="body">The exact binary part.</param>
/// <param name="reader">The bounded multipart envelope reader.</param>
internal sealed class TeamsMultipartFileStream(Stream body, MultipartReader reader) : Stream {
    bool ended;

    /// <inheritdoc />
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) {
        int read = await body.ReadAsync(buffer, cancellationToken);
        if (read == 0 && !ended) {
            ended = true;
            if (await reader.ReadNextSectionAsync(cancellationToken) != null) throw new IOException("Unexpected multipart section.");
        }
        return read;
    }

    /// <inheritdoc />
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <inheritdoc />
    public override bool CanRead => true;

    /// <inheritdoc />
    public override bool CanWrite => false;

    /// <inheritdoc />
    public override bool CanSeek => false;

    /// <inheritdoc />
    public override long Length => throw new NotSupportedException();

    /// <inheritdoc />
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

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
