namespace Backend.Extensions;

/// <summary>
/// extension methods for streams
/// </summary>
public static class StreamExtensions
{

    /// <summary>
    /// converts a stream to a memory stream
    /// </summary>
    /// <param name="stream">stream to convert</param>
    /// <returns>converted stream</returns>
    public static async Task<MemoryStream> ToMemoryStream(this Stream stream)
    {
        if (stream is MemoryStream ms)
            return ms;

        ms = new();
        await stream.CopyToAsync(ms);
        return ms;
    }

    /// <summary>
    /// converts a stream to a byte array
    /// </summary>
    /// <param name="stream">stream to convert</param>
    /// <returns>data of stream</returns>
    public static async Task<byte[]> ToByteArray(this Stream stream)
    {
        MemoryStream memory = await ToMemoryStream(stream);
        return memory.ToArray();
    }

    /// <summary>
    /// reads a stream into a byte array unless it holds more than allowed
    /// </summary>
    /// <param name="stream">stream to read</param>
    /// <param name="maximumLength">largest number of bytes accepted</param>
    /// <param name="ct">cancellation of the read</param>
    /// <returns>data of the stream, null when it exceeds <paramref name="maximumLength"/></returns>
    public static async Task<byte[]> ToByteArray(this Stream stream, int maximumLength, CancellationToken ct)
    {
        using MemoryStream data = new();
        byte[] buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) != 0)
        {
            if (data.Length + read > maximumLength)
                return null;
            data.Write(buffer, 0, read);
        }

        return data.ToArray();
    }
}