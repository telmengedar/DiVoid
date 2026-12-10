using System.Runtime.Serialization;
using Pooshit.Reflection;

namespace Backend.Models.Teams;

/// <summary>The protected Teams approval view projection.</summary>
[ReflectType]
public sealed class TeamsApprovalView {
    /// <summary>The registration binding.</summary>
    [DataMember(Name = "registration", IsRequired = true)]
    public TeamsApprovalRegistration Registration { get; set; }

    /// <summary>The registration hash binding.</summary>
    [DataMember(Name = "registrationHash", IsRequired = true)]
    public string RegistrationHash { get; set; }

    /// <summary>The final card json binding.</summary>
    [DataMember(Name = "finalCardJson", IsRequired = true)]
    public string FinalCardJson { get; set; }

    /// <summary>The card hash binding.</summary>
    [DataMember(Name = "cardHash", IsRequired = true)]
    public string CardHash { get; set; }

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
