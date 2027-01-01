namespace Backend.tests.Fixtures;

/// <summary>Bytes which arrive a few at a time, as over a network.</summary>
/// <param name="content">The bytes.</param>
/// <param name="piece">The most one read returns.</param>
public sealed class PiecewiseStream(byte[] content, int piece) : MemoryStream(content) {
    /// <inheritdoc />
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        base.ReadAsync(buffer[..Math.Min(piece, buffer.Length)], cancellationToken);
}
