using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>The description of one attached Slack file.</summary>
[ReflectType]
public sealed class SlackFile {
    /// <summary>The Slack file identifier.</summary>
    public string Id { get; set; }

    /// <summary>The supplied file name.</summary>
    public string Name { get; set; }

    /// <summary>The supplied media type.</summary>
    public string Mimetype { get; set; }

    /// <summary>The supplied size in bytes.</summary>
    public long? Size { get; set; }
}
