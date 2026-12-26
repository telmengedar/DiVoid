using System;
using System.Collections.Generic;
using System.Linq;

namespace Backend.Formatters;

/// <summary>
/// names the fields of read records which a request type ignores instead of refusing them as unknown
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class AcceptedReadFields : Attribute {
    readonly HashSet<string> names;

    /// <summary>
    /// creates a new <see cref="AcceptedReadFields"/> for the properties of records
    /// </summary>
    /// <param name="records">types which are read and sent back as this request type</param>
    public AcceptedReadFields(params Type[] records)
        : this(records.SelectMany(r => r.GetProperties()).Select(p => p.Name).ToArray()) {
    }

    /// <summary>
    /// creates a new <see cref="AcceptedReadFields"/> for fields of records this type can not reference
    /// </summary>
    /// <param name="names">names of the fields</param>
    public AcceptedReadFields(params string[] names) => this.names = new(names, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// whether a field is one of the accepted ones
    /// </summary>
    /// <param name="name">name as it was sent</param>
    /// <returns>true if the field is ignored without refusing the request</returns>
    public bool Accepts(string name) => names.Contains(name);
}
