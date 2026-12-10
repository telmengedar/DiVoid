using System.Runtime.Serialization;
using Pooshit.Reflection;

namespace Backend.Models.Teams;

/// <summary>The protected Teams approval proof projection.</summary>
[ReflectType]
public sealed class TeamsApprovalProof {
    /// <summary>The version binding.</summary>
    [DataMember(Name = "version", IsRequired = true)]
    public int Version { get; set; }

    /// <summary>The issuer binding id binding.</summary>
    [DataMember(Name = "issuerBindingId", IsRequired = true)]
    public string IssuerBindingId { get; set; }

    /// <summary>The issuer binding revision binding.</summary>
    [DataMember(Name = "issuerBindingRevision", IsRequired = true)]
    public string IssuerBindingRevision { get; set; }

    /// <summary>The approval id binding.</summary>
    [DataMember(Name = "approvalId", IsRequired = true)]
    public string ApprovalId { get; set; }

    /// <summary>The effect id binding.</summary>
    [DataMember(Name = "effectId", IsRequired = true)]
    public string EffectId { get; set; }

    /// <summary>The realm id binding.</summary>
    [DataMember(Name = "realmId", IsRequired = true)]
    public string RealmId { get; set; }

    /// <summary>The task id binding.</summary>
    [DataMember(Name = "taskId", IsRequired = true)]
    public string TaskId { get; set; }

    /// <summary>The request hash binding.</summary>
    [DataMember(Name = "requestHash", IsRequired = true)]
    public string RequestHash { get; set; }

    /// <summary>The presentation hash binding.</summary>
    [DataMember(Name = "presentationHash", IsRequired = true)]
    public string PresentationHash { get; set; }

    /// <summary>The registration hash binding.</summary>
    [DataMember(Name = "registrationHash", IsRequired = true)]
    public string RegistrationHash { get; set; }

    /// <summary>The intent hash binding.</summary>
    [DataMember(Name = "intentHash", IsRequired = true)]
    public string IntentHash { get; set; }

    /// <summary>The code hash binding.</summary>
    [DataMember(Name = "codeHash", IsRequired = true)]
    public string CodeHash { get; set; }

    /// <summary>The profile hash binding.</summary>
    [DataMember(Name = "profileHash", IsRequired = true)]
    public string ProfileHash { get; set; }

    /// <summary>The adapter revision binding.</summary>
    [DataMember(Name = "adapterRevision", IsRequired = true)]
    public string AdapterRevision { get; set; }

    /// <summary>The target binding hash binding.</summary>
    [DataMember(Name = "targetBindingHash", IsRequired = true)]
    public string TargetBindingHash { get; set; }

    /// <summary>The test binding hash binding.</summary>
    [DataMember(Name = "testBindingHash", IsRequired = true)]
    public string TestBindingHash { get; set; }

    /// <summary>The record hash binding.</summary>
    [DataMember(Name = "recordHash", IsRequired = true)]
    public string RecordHash { get; set; }

    /// <summary>The test receipt hash binding.</summary>
    [DataMember(Name = "testReceiptHash", IsRequired = true)]
    public string TestReceiptHash { get; set; }

    /// <summary>The card hash binding.</summary>
    [DataMember(Name = "cardHash", IsRequired = true)]
    public string CardHash { get; set; }

    /// <summary>The approver binding id binding.</summary>
    [DataMember(Name = "approverBindingId", IsRequired = true)]
    public string ApproverBindingId { get; set; }

    /// <summary>The approver binding revision binding.</summary>
    [DataMember(Name = "approverBindingRevision", IsRequired = true)]
    public string ApproverBindingRevision { get; set; }

    /// <summary>The expires at binding.</summary>
    [DataMember(Name = "expiresAt", IsRequired = true)]
    public long ExpiresAt { get; set; }

    /// <summary>The send binding.</summary>
    [DataMember(Name = "send", IsRequired = true)]
    public TeamsApprovalSend Send { get; set; }

    /// <summary>The eligibility binding.</summary>
    [DataMember(Name = "eligibility", IsRequired = true)]
    public TeamsApprovalEligibility Eligibility { get; set; }

    /// <summary>The decision binding.</summary>
    [DataMember(Name = "decision", IsRequired = true)]
    public TeamsApprovalDecision Decision { get; set; }
}
