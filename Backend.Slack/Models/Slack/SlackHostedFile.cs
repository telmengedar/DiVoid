using System.Runtime.Serialization;
using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>A file as Slack's file lookups describe it.</summary>
[ReflectType]
public sealed class SlackHostedFile {
    /// <summary>The Slack file identifier.</summary>
    public string Id { get; set; }

    /// <summary>The supplied file name.</summary>
    public string Name { get; set; }

    /// <summary>The supplied media type.</summary>
    public string Mimetype { get; set; }

    /// <summary>The size in bytes.</summary>
    public long? Size { get; set; }

    /// <summary>How Slack keeps the file.</summary>
    public string Mode { get; set; }

    /// <summary>Whether the bytes are kept outside Slack.</summary>
    [DataMember(Name = "is_external")]
    public bool? IsExternal { get; set; }

    /// <summary>The address of the bytes which needs the bot token.</summary>
    [DataMember(Name = "url_private")]
    public string UrlPrivate { get; set; }

    /// <summary>The download form of that address.</summary>
    [DataMember(Name = "url_private_download")]
    public string UrlPrivateDownload { get; set; }

    /// <summary>The messages which show the file, by kind of conversation and conversation.</summary>
    public Dictionary<string, Dictionary<string, SlackShare[]>> Shares { get; set; }
}
