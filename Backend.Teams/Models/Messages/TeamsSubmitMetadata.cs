using Pooshit.Reflection;

namespace Backend.Models.Messages;

/// <summary>Untrusted card-answer data and supplied card correlation.</summary>
[ReflectType]
public sealed class TeamsSubmitMetadata {
    /// <summary>The whole submitted JSON object.</summary>
    public Dictionary<string, object> Data { get; set; }

    /// <summary>The supplied native card activity identifier, when present.</summary>
    public string ReplyToId { get; set; }

    /// <summary>The optional server-issued protected decision lookup reference.</summary>
    public string DecisionRef { get; set; }
}
