using System.Security.Cryptography;
using Backend.Models.Messages;

namespace Backend.Services.Slack;

/// <summary>Passes the bytes of one staged file through and checks them against their description.</summary>
/// <param name="source">The unread file bytes.</param>
/// <param name="file">The declared file identity.</param>
/// <param name="digest">The SHA-256 hash of the passed bytes.</param>
/// <param name="limit">Cancels further reading.</param>
sealed class SlackUploadStream(Stream source, MessageFileDescriptor file, IncrementalHash digest, CancellationToken limit) : Stream {
    long count;
    bool broken;
    bool ended;

    /// <summary>Whether all bytes passed and match the declared size and digest.</summary>
    public bool Verified => ended && !broken && count == file.Size && Convert.ToHexStringLower(digest.GetCurrentHash()) == file.Sha256;

    /// <summary>Whether the bytes are known not to be the declared file.</summary>
    public bool Refuted => broken || ended && !Verified;

    /// <inheritdoc />
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) {
        limit.ThrowIfCancellationRequested();
        int read;
        try {
            read = await source.ReadAsync(buffer, cancellationToken);
        } catch (IOException) {
            broken = true;
            throw;
        }
        if (read == 0) {
            ended = true;
            return 0;
        }
        count += read;
        if (count > file.Size) {
            broken = true;
            throw new IOException("The file is longer than declared.");
        }
        digest.AppendData(buffer.Span[..read]);
        return read;
    }

    /// <inheritdoc />
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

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
