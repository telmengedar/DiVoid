using Pooshit.AspNetCore.Services.Data;

namespace Backend.Models.ScriptRequests;

/// <summary>Filter of a listing of script requests.</summary>
public sealed class ScriptRequestFilter : ListFilter {
    /// <summary>The states to list, all when empty.</summary>
    public ScriptRequestState[] State { get; set; }
}
