using System.Runtime.Serialization;
using Pooshit.Reflection;

namespace Backend.Models.Teams;

/// <summary>The protected Teams approval registration projection.</summary>
[ReflectType]
public sealed class TeamsApprovalRegistration {
    /// <summary>The version binding.</summary>
    [DataMember(Name = "version", IsRequired = true)]
    public int Version { get; set; }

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

    /// <summary>The real target binding.</summary>
    [DataMember(Name = "realTarget", IsRequired = true)]
    public TeamsApprovalRealTarget RealTarget { get; set; }

    /// <summary>The test target binding.</summary>
    [DataMember(Name = "testTarget", IsRequired = true)]
    public TeamsApprovalTestTarget TestTarget { get; set; }

    /// <summary>The record json binding.</summary>
    [DataMember(Name = "recordJson", IsRequired = true)]
    public string RecordJson { get; set; }

    /// <summary>The record hash binding.</summary>
    [DataMember(Name = "recordHash", IsRequired = true)]
    public string RecordHash { get; set; }

    /// <summary>The test binding.</summary>
    [DataMember(Name = "test", IsRequired = true)]
    public TeamsApprovalTest Test { get; set; }

    /// <summary>The approver binding id binding.</summary>
    [DataMember(Name = "approverBindingId", IsRequired = true)]
    public string ApproverBindingId { get; set; }

    /// <summary>The approver binding revision binding.</summary>
    [DataMember(Name = "approverBindingRevision", IsRequired = true)]
    public string ApproverBindingRevision { get; set; }

    /// <summary>The expires at binding.</summary>
    [DataMember(Name = "expiresAt", IsRequired = true)]
    public long ExpiresAt { get; set; }
}
