using Pooshit.AspNetCore.Services.Errors;
using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>The body of a send or list Slack did not confirm.</summary>
/// <param name="code">The stable error category.</param>
/// <param name="text">The fixed description.</param>
[ReflectType]
public sealed class SlackSendError(string code, string text) : ErrorResponse(code, text) {
    /// <summary>The error code Slack answered.</summary>
    public string SlackCode { get; set; }

    /// <summary>The seconds Slack asks to wait before an explicit retry.</summary>
    public int? RetryAfter { get; set; }
}
