using System.Runtime.Serialization;
using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>The paging part of a Slack list answer.</summary>
[ReflectType]
public sealed class SlackResponseMetadata {
    /// <summary>The cursor of the next page, empty on the last one.</summary>
    [DataMember(Name = "next_cursor")]
    public string NextCursor { get; set; }
}
