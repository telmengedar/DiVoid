using Pooshit.Ocelot.Fields;

namespace Backend.Models.ScriptRequests;

/// <summary>Names the fields a listing of script requests can be sorted by.</summary>
public sealed class ScriptRequestMapper() : FieldMapper<ScriptRequestDetails, ScriptRequest>(Mappings()) {
    static IEnumerable<FieldMapping<ScriptRequestDetails>> Mappings() {
        yield return new FieldMapping<ScriptRequestDetails, long>("id", r => r.Id, (r, v) => r.Id = v);
        yield return new FieldMapping<ScriptRequestDetails, string>("script", r => r.Script, (r, v) => r.Script = v);
        yield return new FieldMapping<ScriptRequestDetails, long>("requesterid", r => r.RequesterId, (r, v) => r.RequesterId = v);
        yield return new FieldMapping<ScriptRequestDetails, DateTime>("createdat", r => r.CreatedAt, (r, v) => r.CreatedAt = v);
    }
}
