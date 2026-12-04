using Pooshit.Ocelot.Entities.Attributes;

namespace Backend.Models.Teams;

/// <summary>A recipient-scoped authenticated Teams observation.</summary>
public sealed class TeamsTarget {
    /// <summary>The complete scoped identity digest.</summary>
    [PrimaryKey, Size(64)]
    public string Key { get; set; }

    /// <summary>The configured bot identity.</summary>
    public string BotAppId { get; set; }

    /// <summary>The authenticated tenant.</summary>
    public string TenantId { get; set; }

    /// <summary>The original DiVoid observation owner.</summary>
    public long RecipientId { get; set; }

    /// <summary>The optimistic concurrency version.</summary>
    public long Revision { get; set; }

    /// <summary>The opaque observed conversation ID.</summary>
    public string ConversationId { get; set; }

    /// <summary>The supplied conversation type.</summary>
    public string Type { get; set; }

    /// <summary>The supplied team ID.</summary>
    public string TeamId { get; set; }

    /// <summary>The last supplied team label.</summary>
    public string TeamName { get; set; }

    /// <summary>The supplied channel ID.</summary>
    public string ChannelId { get; set; }

    /// <summary>The last supplied channel label.</summary>
    public string ChannelName { get; set; }

    /// <summary>The latest observed bot membership, or unknown.</summary>
    public bool? Installed { get; set; }

    /// <summary>The private authenticated Connector URL.</summary>
    public string ServiceUrl { get; set; }

    /// <summary>The native bot channel account.</summary>
    public string BotId { get; set; }

    /// <summary>The observed personal conversation account.</summary>
    public string PersonalUserId { get; set; }

    /// <summary>The last installation observation time in UTC.</summary>
    public DateTime? InstallationAt { get; set; }

    /// <summary>The last installation observation activity ID.</summary>
    public string InstallationActivityId { get; set; }
}
