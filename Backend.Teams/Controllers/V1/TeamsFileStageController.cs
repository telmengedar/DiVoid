using System.Net;
using System.Text;
using Backend.Auth;
using Backend.Errors.Exceptions;
using Backend.Models.Teams;
using Backend.Services.Teams;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using Pooshit.Json;
using Pooshit.AspNetCore.Services.Errors.Exceptions;

namespace Backend.Controllers.V1;

/// <summary>Stages one exact file under an existing caller-supplied logical operation UUID.</summary>
/// <param name="teams">The existing Teams transport and authority owner.</param>
[ApiController, Authorize(Policy = "write"), TeamsStreamingMultipart]
public sealed class TeamsFileStageController(TeamsMessageService teams) : ControllerBase {
    /// <summary>Stages a free-send payload after ordinary sender authorization.</summary>
    /// <param name="sendId">The saved UUIDv4.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The safe stage receipt without native effects.</returns>
    [HttpPut("api/teams/messages/{sendId:guid}/file"), RequestSizeLimit(TeamsMessageService.MaxFileSendBytes + 32768)]
    public Task<TeamsFileReceipt> Send(Guid sendId, CancellationToken ct) => Stage(0, sendId, ct);

    /// <summary>Stages a UUID reply payload under original-recipient authority.</summary>
    /// <param name="messageId">The original replyable inbox identifier.</param>
    /// <param name="replyId">The saved nonzero reply UUID.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The safe stage receipt without native effects.</returns>
    [HttpPut("api/messages/{messageId:long}/replies/{replyId:guid}/file"), RequestSizeLimit(TeamsMessageService.MaxFileSendBytes + 32768)]
    public Task<TeamsFileReceipt> Reply(long messageId, Guid replyId, CancellationToken ct) => Stage(messageId, replyId, ct);

    async Task<TeamsFileReceipt> Stage(long message, Guid id, CancellationToken ct) {
        long caller = User.GetDivoidUserId();
        await teams.AuthorizeFileStageAsync(caller, message, id);
        if (Request.QueryString.HasValue || !MediaTypeHeaderValue.TryParse(Request.ContentType, out MediaTypeHeaderValue contentType) ||
            !contentType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase)) throw Invalid();
        string boundary = HeaderUtilities.RemoveQuotes(contentType.Boundary).Value;
        if (string.IsNullOrWhiteSpace(boundary) || boundary.Length > 128) throw Invalid();
        MultipartReader reader = new(boundary, Request.Body) { HeadersCountLimit = 8, HeadersLengthLimit = 8192, BodyLengthLimit = TeamsMessageService.MaxFileSendBytes };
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
        TeamsFileDescriptor descriptor;
        try { descriptor = Json.Read<TeamsFileDescriptor>(new UTF8Encoding(false, true).GetString(data.ToArray())); }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or ArgumentException or FormatException) { throw Invalid(); }
        MultipartSection binary = await reader.ReadNextSectionAsync(ct);
        if (binary == null || !ContentDispositionHeaderValue.TryParse(binary.ContentDisposition, out disposition) ||
            HeaderUtilities.RemoveQuotes(disposition.Name).Value != "file") throw Invalid();
        using Stream stream = new TeamsMultipartFileStream(binary.Body, reader);
        return await teams.StageFileAsync(caller, message, id, descriptor, stream, ct);
    }

    static MessageReplyException Invalid() => new(HttpStatusCode.BadRequest, "invalid-file", "Supply bounded metadata followed by exactly one binary file part.");
}
