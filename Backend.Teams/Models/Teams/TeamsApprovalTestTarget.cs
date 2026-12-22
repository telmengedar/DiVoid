using System.Runtime.Serialization;
using Pooshit.Reflection;

namespace Backend.Models.Teams;

/// <summary>The protected Teams approval testtarget projection.</summary>
[ReflectType]
public sealed class TeamsApprovalTestTarget {
    /// <summary>The method binding.</summary>
    [DataMember(Name = "method", IsRequired = true)]
    public string Method { get; set; }

    /// <summary>The url binding.</summary>
    [DataMember(Name = "url", IsRequired = true)]
    public string Url { get; set; }

    /// <summary>The isolation label binding.</summary>
    [DataMember(Name = "isolationLabel", IsRequired = true)]
    public string IsolationLabel { get; set; }
}
