namespace Backend.tests.Fixtures;

/// <summary>Fails any body read at the synthetic rejected-response boundary.</summary>
public sealed class TeamsUnreadableBodyStream() : MemoryStream(new byte[64]) {
    public override int Read(byte[] buffer, int offset, int count) => throw new InvalidOperationException("private-body-read-marker");
    public override int Read(Span<byte> buffer) => throw new InvalidOperationException("private-body-read-marker");
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => throw new InvalidOperationException("private-body-read-marker");
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => throw new InvalidOperationException("private-body-read-marker");
}
