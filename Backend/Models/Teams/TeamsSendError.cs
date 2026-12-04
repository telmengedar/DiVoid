using Pooshit.AspNetCore.Services.Errors;

namespace Backend.Models.Teams;

/// <summary>A safe upstream Teams failure response.</summary>
public sealed class TeamsSendError(string code, string text) : ErrorResponse(code, text) {
    /// <summary>The observed upstream HTTP status.</summary>
    public int? TeamsStatus { get; set; }

    /// <summary>The selected bounded upstream error code.</summary>
    public string TeamsCode { get; set; }
}
