using Pooshit.Ocelot.Entities.Attributes;

namespace Backend.Models.Teams;

/// <summary>A recipient-scoped authenticated Teams observation.</summary>
public sealed class TeamsPerson {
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

    /// <summary>The opaque Teams channel account ID.</summary>
    public string UserId { get; set; }

    /// <summary>The last supplied directory object ID.</summary>
    public string AadObjectId { get; set; }

    /// <summary>The last supplied untrusted display label.</summary>
    public string DisplayName { get; set; }

    /// <summary>The latest server observation in UTC.</summary>
    public DateTime LastSeen { get; set; }

    /// <summary>The private source route identity.</summary>
    public string SourceTargetKey { get; set; }
}
