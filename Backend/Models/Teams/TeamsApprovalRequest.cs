using Backend.Models.Messages;
using Pooshit.Ocelot.Entities.Attributes;

namespace Backend.Models.Teams;

/// <summary>An immutable private approval registration and its native lifecycle.</summary>
public sealed class TeamsApprovalRequest {
    /// <summary>The approval id snapshot.</summary>
    [PrimaryKey, Size(36)]
    public string ApprovalId { get; set; }

    /// <summary>The registrar user id snapshot.</summary>
    [DefaultValue(0)]
    public long RegistrarUserId { get; set; }

    /// <summary>The realm id snapshot.</summary>
    public string RealmId { get; set; }

    /// <summary>The registration json snapshot.</summary>
    public string RegistrationJson { get; set; }

    /// <summary>The registration hash snapshot.</summary>
    public string RegistrationHash { get; set; }

    /// <summary>The binding json snapshot.</summary>
    public string BindingJson { get; set; }

    /// <summary>The binding hash snapshot.</summary>
    public string BindingHash { get; set; }

    /// <summary>The final card json snapshot.</summary>
    public string FinalCardJson { get; set; }

    /// <summary>The card hash snapshot.</summary>
    public string CardHash { get; set; }

    /// <summary>The payload json snapshot.</summary>
    public string PayloadJson { get; set; }

    /// <summary>The send id snapshot.</summary>
    public string SendId { get; set; }

    /// <summary>The expires at snapshot.</summary>
    [DefaultValue(0)]
    public long ExpiresAt { get; set; }

    /// <summary>The retain until snapshot.</summary>
    [DefaultValue(0), Index("retention")]
    public long RetainUntil { get; set; }

    /// <summary>The state snapshot.</summary>
    [DefaultValue(0)]
    public TeamsReplyState State { get; set; }

    /// <summary>The attempt started at snapshot.</summary>
    public long? AttemptStartedAt { get; set; }

    /// <summary>The accepted at snapshot.</summary>
    public long? AcceptedAt { get; set; }

    /// <summary>The outbound activity id snapshot.</summary>
    public string OutboundActivityId { get; set; }

    /// <summary>The decision ref snapshot.</summary>
    public string DecisionRef { get; set; }

    /// <summary>The decision json snapshot.</summary>
    public string DecisionJson { get; set; }
}
