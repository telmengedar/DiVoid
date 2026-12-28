using System.Net;

namespace Backend.tests.Fixtures;

/// <summary>A request body whose length is not announced.</summary>
public sealed class UnsizedContent(byte[] data) : HttpContent {

    /// <inheritdoc />
    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(data).AsTask();

    /// <inheritdoc />
    protected override bool TryComputeLength(out long length) {
        length = 0;
        return false;
    }
}
