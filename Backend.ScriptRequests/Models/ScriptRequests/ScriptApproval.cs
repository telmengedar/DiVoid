using Pooshit.Reflection;

namespace Backend.Models.ScriptRequests;

/// <summary>The Yes to a script request.</summary>
[ReflectType]
public sealed class ScriptApproval {
    /// <summary>The checksum a free change or a request with files was read with; other requests need none.</summary>
    public string Checksum { get; set; }
}
