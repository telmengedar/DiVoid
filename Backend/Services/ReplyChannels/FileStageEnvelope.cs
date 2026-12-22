using System.Net;
using System.Text;
using Backend.Errors.Exceptions;
using Backend.Models.Messages;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using Pooshit.Json;

namespace Backend.Services.ReplyChannels;

/// <summary>The bounded multipart envelope of one staged file: JSON metadata followed by exactly one binary part.</summary>
public static class FileStageEnvelope {
    /// <summary>The largest stageable file.</summary>
    public const long MaxFileBytes = 62_586_880;

    /// <summary>The largest request body which carries a file and its envelope.</summary>
    public const long MaxRequestBytes = MaxFileBytes + 32768;

    /// <summary>Reads the envelope of an authorized request and passes its descriptor and unread bytes on.</summary>
    /// <typeparam name="T">The stage receipt of the channel.</typeparam>
    /// <param name="request">The multipart request.</param>
    /// <param name="stage">Consumes the descriptor and the file bytes.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The result of <paramref name="stage"/>.</returns>
    public static async Task<T> ReadAsync<T>(HttpRequest request, Func<MessageFileDescriptor, Stream, Task<T>> stage, CancellationToken ct) {
        if (request.QueryString.HasValue || !MediaTypeHeaderValue.TryParse(request.ContentType, out MediaTypeHeaderValue contentType) ||
            !contentType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase)) throw Invalid();
        string boundary = HeaderUtilities.RemoveQuotes(contentType.Boundary).Value;
        if (string.IsNullOrWhiteSpace(boundary) || boundary.Length > 128) throw Invalid();
        MultipartReader reader = new(boundary, request.Body) { HeadersCountLimit = 8, HeadersLengthLimit = 8192, BodyLengthLimit = MaxFileBytes };
        MultipartSection metadata = await reader.ReadNextSectionAsync(ct);
        if (metadata == null || !ContentDispositionHeaderValue.TryParse(metadata.ContentDisposition, out ContentDispositionHeaderValue disposition) ||
            HeaderUtilities.RemoveQuotes(disposition.Name).Value != "metadata") throw Invalid();
        using MemoryStream data = new();
        byte[] buffer = new byte[1024];
        int read;
        while ((read = await metadata.Body.ReadAsync(buffer, ct)) != 0) {
            if (data.Length + read > 8192) throw Invalid();
            await data.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        MessageFileDescriptor descriptor;
        try { descriptor = Json.Read<MessageFileDescriptor>(new UTF8Encoding(false, true).GetString(data.ToArray())); }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or ArgumentException or FormatException) { throw Invalid(); }
        MultipartSection binary = await reader.ReadNextSectionAsync(ct);
        if (binary == null || !ContentDispositionHeaderValue.TryParse(binary.ContentDisposition, out disposition) ||
            HeaderUtilities.RemoveQuotes(disposition.Name).Value != "file") throw Invalid();
        using Stream stream = new MultipartFileStream(binary.Body, reader);
        return await stage(descriptor, stream);
    }

    static MessageReplyException Invalid() => new(HttpStatusCode.BadRequest, "invalid-file", "Supply bounded metadata followed by exactly one binary file part.");
}
