using Backend.Models.Nodes;

namespace Backend.Models.Imports;

/// <summary>
/// link as a package lists it
/// </summary>
/// <param name="SourceId">number of the source node</param>
/// <param name="TargetId">number of the target node</param>
/// <param name="LinkType">direction of the link</param>
/// <param name="Context">label of the link</param>
public record PackageLink(long SourceId, long TargetId, LinkType LinkType, string Context);
