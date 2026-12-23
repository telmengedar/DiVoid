using System.Runtime.Serialization;
using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>Where Slack takes the bytes of one new file.</summary>
[ReflectType]
public sealed class SlackUploadTarget : SlackResponse {
    /// <summary>The single-use address of the upload.</summary>
    [DataMember(Name = "upload_url")]
    public string UploadUrl { get; set; }

    /// <summary>The identifier the completed file will have.</summary>
    [DataMember(Name = "file_id")]
    public string FileId { get; set; }
}
