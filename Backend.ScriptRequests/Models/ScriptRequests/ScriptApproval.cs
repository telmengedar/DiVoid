using Pooshit.Reflection;

namespace Backend.Models.ScriptRequests;

/// <summary>The Yes to a script request.</summary>
[ReflectType]
public sealed class ScriptApproval {
    /// <summary>The checksum the free change was read with; a known script needs none.</summary>
    public string Checksum { get; set; }
}
