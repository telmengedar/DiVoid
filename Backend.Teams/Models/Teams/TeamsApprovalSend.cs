using System.Runtime.Serialization;
using Pooshit.Reflection;

namespace Backend.Models.Teams;

/// <summary>The protected Teams approval send projection.</summary>
[ReflectType]
public sealed class TeamsApprovalSend {
    /// <summary>The state binding.</summary>
    [DataMember(Name = "state", IsRequired = true)]
    public string State { get; set; }

    /// <summary>The send id binding.</summary>
    [DataMember(Name = "sendId", IsRequired = true)]
    public string SendId { get; set; }

    /// <summary>The outbound activity id binding.</summary>
    [DataMember(Name = "outboundActivityId", IsRequired = true)]
    public string OutboundActivityId { get; set; }

    /// <summary>The accepted at binding.</summary>
    [DataMember(Name = "acceptedAt", IsRequired = true)]
    public long? AcceptedAt { get; set; }
}
