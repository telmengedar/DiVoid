using Backend.Models.Imports;
using Backend.Services.ChangeStreams;
using Backend.Services.Imports;
using Backend.Services.NodeChanges;
using Backend.Services.Transactions;
using Pooshit.Ocelot.Entities;

namespace Backend.tests.Fixtures;

/// <summary>
/// runs the import service in this process, for tests which stand between it and the database
/// </summary>
public static class ImportRun {

    /// <summary>
    /// imports a written package
    /// </summary>
    /// <param name="database">access to the prepared database</param>
    /// <param name="package">package which was written</param>
    /// <param name="release">checksum of its release mark</param>
    /// <param name="observers">told about every recorded change</param>
    /// <returns>report of the import</returns>
    public static Task<ImportReport> Of(IEntityManager database, ReleasedPackage package, string release, params INodeChangeObserver[] observers) {
        UnitOfWorkRunner units = new(database, new ChangeHub(), observers);
        NodeImporter nodes = new(database, units);
        ImportService service = new(database, new ImportTargetService(database, units), new PackageReader(), new ImportMemory(database, units), nodes, new LinkImporter(database, units, nodes));
        return service.Run(package.Folder, release, false);
    }
}
