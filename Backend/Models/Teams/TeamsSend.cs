using Backend.Models.Messages;
using Pooshit.Ocelot.Entities.Attributes;

namespace Backend.Models.Teams;

/// <summary>A private durable Teams send receipt and audit row.</summary>
public sealed class TeamsSend {
    /// <summary>The complete caller/send identity digest.</summary>
    [PrimaryKey, Size(64)]
    public string Key { get; set; }

    /// <summary>The original authenticated sender.</summary>
    [DefaultValue(0)]
    public long CallerId { get; set; }

    /// <summary>The canonical caller UUIDv4.</summary>
    public string SendId { get; set; }

    /// <summary>The requested conversation target.</summary>
    public string ConversationId { get; set; }

    /// <summary>The requested account target.</summary>
    public string UserId { get; set; }

    /// <summary>The immutable payload format.</summary>
    public string Format { get; set; }

    /// <summary>The complete canonical request digest.</summary>
    public string BodyHash { get; set; }

    /// <summary>The durable attempt state.</summary>
    [DefaultValue(0)]
    public TeamsReplyState State { get; set; }

    /// <summary>The accepted send time in UTC Unix seconds.</summary>
    [DefaultValue(0)]
    public long CreatedAt { get; set; }

    /// <summary>The last claimed attempt time in UTC Unix seconds.</summary>
    public long? AttemptStartedAt { get; set; }

    /// <summary>The frozen private registry identity.</summary>
    public string TargetKey { get; set; }

    /// <summary>The frozen configured bot identity.</summary>
    public string BotAppId { get; set; }

    /// <summary>The frozen authenticated activity tenant.</summary>
    public string TenantId { get; set; }

    /// <summary>The frozen private Connector URL.</summary>
    public string ServiceUrl { get; set; }

    /// <summary>The frozen native bot account.</summary>
    public string BotId { get; set; }

    /// <summary>The frozen containing channel or conversation.</summary>
    public string NativeConversationId { get; set; }

    /// <summary>The confirmed containing conversation.</summary>
    public string ResolvedConversationId { get; set; }

    /// <summary>The immutable channel root.</summary>
    public string ThreadRootActivityId { get; set; }

    /// <summary>The confirmed outbound activity ID.</summary>
    public string OutboundActivityId { get; set; }

    /// <summary>The observed upstream failure status.</summary>
    public int? TeamsStatus { get; set; }

    /// <summary>The selected upstream error code.</summary>
    public string TeamsCode { get; set; }
}
