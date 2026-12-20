namespace Backend.Models.Teams;

/// <summary>A public Teams free-send payload.</summary>
public sealed class TeamsSendMention {
    /// <summary>The exact Teams account ID.</summary>
    public string Id { get; set; }

    /// <summary>The literal display label used in mention tags.</summary>
    public string Name { get; set; }
}
