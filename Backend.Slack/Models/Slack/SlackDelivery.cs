using Backend.Models.Messages;
using Pooshit.Ocelot.Entities.Attributes;

namespace Backend.Models.Slack;

/// <summary>One logical send to Slack with its frozen destination and outcome.</summary>
public sealed class SlackDelivery {
    /// <summary>The inbox message which is answered.</summary>
    [Unique("delivery"), Index("origin"), DefaultValue(0)]
    public long MessageId { get; set; }

    /// <summary>The user who sends.</summary>
    [Unique("delivery"), DefaultValue(0)]
    public long CallerId { get; set; }

    /// <summary>The caller's canonical nonzero UUID of this send.</summary>
    [Unique("delivery"), Size(36)]
    public string SendId { get; set; }

    /// <summary>The conversation frozen with the claim.</summary>
    public string ConversationId { get; set; }

    /// <summary>The thread frozen with the claim, absent for a message outside threads.</summary>
    public string ThreadTs { get; set; }

    /// <summary>The digest of the payload of this UUID.</summary>
    [Size(64)]
    public string BodyHash { get; set; }

    /// <summary>The claim and external outcome.</summary>
    [DefaultValue(0)]
    public DeliveryState State { get; set; }

    /// <summary>The start of the latest attempt in UTC Unix seconds.</summary>
    public long? AttemptStartedAt { get; set; }

    /// <summary>The timestamp Slack confirmed for the posted message.</summary>
    public string SlackTs { get; set; }

    /// <summary>The error code Slack answered.</summary>
    public string ErrorCode { get; set; }

    /// <summary>The name of the sent file, absent for a send without a file.</summary>
    [Size(200)]
    public string FileName { get; set; }

    /// <summary>The media type of the sent file.</summary>
    public string FileType { get; set; }

    /// <summary>The byte count of the sent file.</summary>
    public long? FileSize { get; set; }

    /// <summary>The SHA-256 digest of the sent file.</summary>
    [Size(64)]
    public string FileSha256 { get; set; }

    /// <summary>The Slack identifier of the latest upload of the file.</summary>
    public string FileId { get; set; }

    /// <summary>Takes over the identity of a file.</summary>
    /// <param name="file">The file, <c>null</c> for a send without one.</param>
    /// <returns>This record.</returns>
    public SlackDelivery With(MessageFileDescriptor file) {
        FileName = file?.Name;
        FileType = file?.ContentType;
        FileSize = file?.Size;
        FileSha256 = file?.Sha256;
        return this;
    }

    /// <summary>Tells whether two records carry the same file, or both none.</summary>
    /// <param name="other">The other record.</param>
    /// <returns>Whether name, type, size and digest match.</returns>
    public bool HasFileOf(SlackDelivery other) =>
        FileName == other.FileName && FileType == other.FileType && FileSize == other.FileSize && FileSha256 == other.FileSha256;

    /// <summary>Describes the file of this send.</summary>
    /// <returns>The description, <c>null</c> for a send without a file.</returns>
    public MessageFileDescriptor File() => FileName == null
        ? null : new MessageFileDescriptor { Name = FileName, ContentType = FileType, Size = FileSize ?? 0, Sha256 = FileSha256 };
}
