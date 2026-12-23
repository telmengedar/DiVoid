namespace Backend.Models.Slack;

/// <summary>The complete bytes of one received file.</summary>
/// <param name="Bytes">The verified bytes, removed when closed.</param>
/// <param name="ContentType">The media type to serve.</param>
/// <param name="Name">The file name.</param>
/// <param name="Sha256">The lowercase SHA-256 digest of the bytes.</param>
public sealed record SlackFileContent(Stream Bytes, string ContentType, string Name, string Sha256);
