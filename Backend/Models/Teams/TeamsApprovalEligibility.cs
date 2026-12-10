using System.Runtime.Serialization;
using Pooshit.Reflection;

namespace Backend.Models.Teams;

/// <summary>The protected Teams approval eligibility projection.</summary>
[ReflectType]
public sealed class TeamsApprovalEligibility {
    /// <summary>The valid binding.</summary>
    [DataMember(Name = "valid", IsRequired = true)]
    public bool Valid { get; set; }

    /// <summary>The checked at binding.</summary>
    [DataMember(Name = "checkedAt", IsRequired = true)]
    public long CheckedAt { get; set; }

    /// <summary>The reason binding.</summary>
    [DataMember(Name = "reason", IsRequired = true)]
    public string Reason { get; set; }
}
