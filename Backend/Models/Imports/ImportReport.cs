namespace Backend.Models.Imports;

/// <summary>
/// outcome of an import in ids, numbers and the part name
/// </summary>
public class ImportReport {

    /// <summary>
    /// name of the part which moves
    /// </summary>
    public string Part { get; set; }

    /// <summary>
    /// numbers of the nodes
    /// </summary>
    public ImportCounts Nodes { get; set; } = new();

    /// <summary>
    /// numbers of the links; those in the package are the ones with both ends in it
    /// </summary>
    public ImportCounts Links { get; set; } = new();

    /// <summary>
    /// changed in this instance while the package stayed as before
    /// </summary>
    public ImportSubjects ChangedHere { get; set; } = new();

    /// <summary>
    /// changed in the package and in this instance
    /// </summary>
    public ImportSubjects Conflicts { get; set; } = new();

    /// <summary>
    /// deleted in this instance
    /// </summary>
    public ImportSubjects DeletedHere { get; set; } = new();

    /// <summary>
    /// brought earlier and now neither released nor left out, or links gone although both ends are there
    /// </summary>
    public ImportSubjects MissingInSource { get; set; } = new();

    /// <summary>
    /// whether the package was a full export, so that <see cref="MissingInSource"/> could be judged
    /// </summary>
    public bool MissingJudged { get; set; }

    /// <summary>
    /// nodes in this instance which the release now leaves out
    /// </summary>
    public List<long> Withdrawn { get; set; } = [];

    /// <summary>
    /// nodes of the package which still need a search vector
    /// </summary>
    public List<long> WithoutVector { get; set; } = [];

    /// <summary>
    /// links for which this package has another value than a newer release brought; the newer value stays
    /// </summary>
    public List<ImportPair> OlderLinks { get; set; } = [];

    /// <summary>
    /// links across the border whose outer end is not there
    /// </summary>
    public List<ImportPair> DroppedLinks { get; set; } = [];

    /// <summary>
    /// roots which were left empty
    /// </summary>
    public List<EmptiedRoot> EmptiedRoots { get; set; } = [];

    /// <summary>
    /// owners the nodes of the package got
    /// </summary>
    public List<OwnerUse> Owners { get; set; } = [];

    /// <summary>
    /// private nodes which belong to the default owner
    /// </summary>
    public List<long> PrivateOnDefaultOwner { get; set; } = [];

    /// <summary>
    /// nodes whose organization was not taken over
    /// </summary>
    public List<long> DroppedOrganizations { get; set; } = [];

    /// <summary>
    /// whether the part is new
    /// </summary>
    public NewPart NewPart { get; set; }

    /// <summary>
    /// whether something was kept or is missing and has to be looked at
    /// </summary>
    /// <returns>true if the import is not simply complete</returns>
    public bool NeedsAttention() =>
        Conflicts.Nodes.Count > 0 || Conflicts.Links.Count > 0 || DeletedHere.Nodes.Count > 0 || DeletedHere.Links.Count > 0
        || MissingInSource.Nodes.Count > 0 || MissingInSource.Links.Count > 0 || Withdrawn.Count > 0;
}
