using System.Runtime.Serialization;
using Pooshit.Reflection;

namespace Backend.Models.Teams;

/// <summary>The protected Teams approval native projection.</summary>
[ReflectType]
public sealed class TeamsApprovalNative {
    /// <summary>The tenant id binding.</summary>
    [DataMember(Name = "tenantId", IsRequired = true)]
    public string TenantId { get; set; }

    /// <summary>The bot app id binding.</summary>
    [DataMember(Name = "botAppId", IsRequired = true)]
    public string BotAppId { get; set; }

    /// <summary>The bot id binding.</summary>
    [DataMember(Name = "botId", IsRequired = true)]
    public string BotId { get; set; }

    /// <summary>The from id binding.</summary>
    [DataMember(Name = "fromId", IsRequired = true)]
    public string FromId { get; set; }

    /// <summary>The aad object id binding.</summary>
    [DataMember(Name = "aadObjectId", IsRequired = true)]
    public string AadObjectId { get; set; }

    /// <summary>The conversation type binding.</summary>
    [DataMember(Name = "conversationType", IsRequired = true)]
    public string ConversationType { get; set; }

    /// <summary>The conversation id binding.</summary>
    [DataMember(Name = "conversationId", IsRequired = true)]
    public string ConversationId { get; set; }

    /// <summary>The click activity id binding.</summary>
    [DataMember(Name = "clickActivityId", IsRequired = true)]
    public string ClickActivityId { get; set; }

    /// <summary>The reply to id binding.</summary>
    [DataMember(Name = "replyToId", IsRequired = true)]
    public string ReplyToId { get; set; }
}
