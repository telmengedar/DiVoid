using Backend.Auth;
using Backend.Models.Teams;
using Backend.Services.ReplyChannels;
using Backend.Services.Teams;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pooshit.AspNetCore.Services.Errors;

namespace Backend.Controllers.V1;

/// <summary>Stages one exact file under an existing caller-supplied logical operation UUID.</summary>
/// <param name="files">The outbound file transfer.</param>
[ApiController, Authorize(Policy = "write"), StreamingMultipart]
public sealed class TeamsFileStageController(ITeamsFileTransferService files) : ControllerBase {
    /// <summary>Stages a free-send payload after ordinary sender authorization.</summary>
    /// <param name="sendId">The saved UUIDv4.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The safe stage receipt without native effects.</returns>
    [HttpPut("api/teams/messages/{sendId:guid}/file"), RequestSizeLimit(FileStageEnvelope.MaxRequestBytes)]
    [ProducesResponseType(200, Type = typeof(TeamsFileReceipt))]
    [ProducesResponseType(400, Type = typeof(ErrorResponse))]
    [ProducesResponseType(401, Type = typeof(ErrorResponse))]
    [ProducesResponseType(403, Type = typeof(ErrorResponse))]
    [ProducesResponseType(409, Type = typeof(ErrorResponse))]
    [ProducesResponseType(413, Type = typeof(ErrorResponse))]
    [ProducesResponseType(500, Type = typeof(ErrorResponse))]
    [ProducesResponseType(503, Type = typeof(ErrorResponse))]
    public async Task<TeamsFileReceipt> Send(Guid sendId, CancellationToken ct) {
        long caller = User.GetDivoidUserId();
        await files.AuthorizeFileStageAsync(caller, 0, sendId);
        return await FileStageEnvelope.ReadAsync(Request, (descriptor, bytes) => files.StageFileAsync(caller, 0, sendId, descriptor, bytes, ct), ct);
    }
}
