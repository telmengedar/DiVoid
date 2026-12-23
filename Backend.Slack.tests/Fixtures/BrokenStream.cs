namespace Backend.tests.Fixtures;

/// <summary>A response body which delivers some bytes and then breaks.</summary>
/// <param name="delivered">The bytes which arrive before the break.</param>
public sealed class BrokenStream(byte[] delivered) : MemoryStream(delivered) {
    /// <inheritdoc />
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        Position < Length ? base.ReadAsync(buffer, cancellationToken) : throw new IOException("The connection broke.");

    /// <inheritdoc />
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
}
