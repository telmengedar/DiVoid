using System.Runtime.Serialization;
using Pooshit.Reflection;

namespace Backend.Models.Teams;

/// <summary>The protected Teams approval realtarget projection.</summary>
[ReflectType]
public sealed class TeamsApprovalRealTarget {
    /// <summary>The method binding.</summary>
    [DataMember(Name = "method", IsRequired = true)]
    public string Method { get; set; }

    /// <summary>The url binding.</summary>
    [DataMember(Name = "url", IsRequired = true)]
    public string Url { get; set; }

    /// <summary>The purpose binding.</summary>
    [DataMember(Name = "purpose", IsRequired = true)]
    public string Purpose { get; set; }
}
