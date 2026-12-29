using Pooshit.Reflection;

namespace Backend.Models.ScriptRequests;

/// <summary>The No to a script request.</summary>
[ReflectType]
public sealed class ScriptRefusal {
    /// <summary>The optional reason.</summary>
    public string Reason { get; set; }
}
