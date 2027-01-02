using Backend.Models.Imports;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Info;

namespace Backend.Services.Imports;

/// <summary>
/// brings a released package into this instance
/// </summary>
public class ImportService(IEntityManager database, ImportTargetService target, PackageReader reader) {
    readonly IEntityManager database = database;
    readonly ImportTargetService target = target;
    readonly PackageReader reader = reader;

    /// <summary>
    /// checks a package completely and writes nothing
    /// </summary>
    /// <param name="folder">folder of the package</param>
    /// <param name="release">checksum of the release mark</param>
    /// <returns>report about the package</returns>
    /// <exception cref="ArgumentException">the database or the package is refused</exception>
    public async Task<ImportReport> Check(string folder, string release) {
        ImportTargetMark mark = await target.RequirePrepared();
        ImportPackage package = reader.Read(folder, release, mark.FirstNewId, database.DBClient.DBInfo is PostgreInfo);
        return new() {
            Part = package.Part,
            Nodes = new() { InPackage = package.Nodes.Length },
            Links = new() { InPackage = package.Links.Length }
        };
    }
}
