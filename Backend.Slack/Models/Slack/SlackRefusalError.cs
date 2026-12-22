using Pooshit.AspNetCore.Services.Errors;
using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>The body of a send refused for a part of its text.</summary>
/// <param name="code">The stable error category.</param>
/// <param name="text">The explanation.</param>
[ReflectType]
public sealed class SlackRefusalError(string code, string text) : ErrorResponse(code, text) {
    /// <summary>The part of the text which caused the refusal.</summary>
    public string RefusedText { get; set; }
}
