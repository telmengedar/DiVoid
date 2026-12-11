namespace Backend.Models.Teams;

/// <summary>A public Teams free-send payload.</summary>
public sealed class TeamsSendReceipt {
    /// <summary>The caller-persisted send UUID.</summary>
    public Guid SendId { get; set; }

    /// <summary>The Teams transport.</summary>
    public string Transport { get; set; }

    /// <summary>The confirmed or uncertain send state.</summary>
    public string State { get; set; }

    /// <summary>The additive native-file workflow receipt.</summary>
    public TeamsFileReceipt File { get; set; }

    /// <summary>The original requested public destination.</summary>
    public TeamsSendTarget Target { get; set; }

    /// <summary>The saved payload format.</summary>
    public string Format { get; set; }

    /// <summary>The Connector-confirmed activity ID.</summary>
    public string OutboundActivityId { get; set; }

    /// <summary>The confirmed containing conversation.</summary>
    public string ResolvedConversationId { get; set; }

    /// <summary>The observed upstream failure status.</summary>
    public int? TeamsStatus { get; set; }

    /// <summary>The selected upstream error code.</summary>
    public string TeamsCode { get; set; }
}
