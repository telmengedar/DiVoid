using System.Runtime.Serialization;
using Pooshit.Reflection;

namespace Backend.Models.Teams;

/// <summary>The protected Teams approval decision projection.</summary>
[ReflectType]
public sealed class TeamsApprovalDecision {
    /// <summary>The decision ref binding.</summary>
    [DataMember(Name = "decisionRef", IsRequired = true)]
    public string DecisionRef { get; set; }

    /// <summary>The answer binding.</summary>
    [DataMember(Name = "answer", IsRequired = true)]
    public string Answer { get; set; }

    /// <summary>The received at binding.</summary>
    [DataMember(Name = "receivedAt", IsRequired = true)]
    public long ReceivedAt { get; set; }

    /// <summary>The native binding.</summary>
    [DataMember(Name = "native", IsRequired = true)]
    public TeamsApprovalNative Native { get; set; }
}
