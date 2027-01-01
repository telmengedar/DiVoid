using System.Buffers.Binary;

namespace Backend.Services.ScriptRequests;

/// <summary>Carries the messages of a database server to the driver, which holds each but a row as a whole in memory.</summary>
public static class QueryMessages {
    /// <summary>The length of a message body after which it is shortened or refused.</summary>
    public const int Longest = 256 * 1024;

    const int Header = 5;

    /// <summary>Copies messages until the server ends, errors and notices shortened to <see cref="Longest"/>, rows whole.</summary>
    /// <param name="server">The messages of the server, without encryption.</param>
    /// <param name="driver">Where they are written to.</param>
    /// <param name="ct">Ends the copy.</param>
    public static async Task CopyAsync(Stream server, Stream driver, CancellationToken ct) {
        byte[] buffer = new byte[Header + Longest];
        while (await server.ReadAtLeastAsync(buffer.AsMemory(0, Header), Header, false, ct) == Header) {
            int length = BinaryPrimitives.ReadInt32BigEndian(buffer.AsSpan(1)) - sizeof(int);
            int held = Math.Min(length, Longest);
            await server.ReadExactlyAsync(buffer.AsMemory(Header, held), ct);

            bool row = buffer[0] == 'D';
            int sent = held;
            if (!row && held < length) {
                if (buffer[0] != 'E' && buffer[0] != 'N')
                    throw new InvalidDataException($"A message '{(char)buffer[0]}' of the database server has {length} bytes");
                sent = Shorten(buffer.AsSpan(Header, held));
                BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(1), sent + sizeof(int));
            }

            await driver.WriteAsync(buffer.AsMemory(0, Header + sent), ct);
            for (int left = length - held; left > 0;) {
                int read = await server.ReadAsync(buffer.AsMemory(0, Math.Min(left, buffer.Length)), ct);
                if (read == 0)
                    return;

                if (row)
                    await driver.WriteAsync(buffer.AsMemory(0, read), ct);
                left -= read;
            }
        }
    }

    static int Shorten(Span<byte> fields) {
        int kept = fields[..^2].TrimEnd((byte)0).Length;
        fields.Slice(kept, 2).Clear();
        return kept + 2;
    }
}
