using Backend.Models.Imports;
using Backend.Models.Nodes;
using Backend.Services.Nodes;
using Backend.Services.Transactions;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;

namespace Backend.Services.Imports;

/// <summary>
/// reads and writes the nodes of an import
/// </summary>
public class NodeImporter(IEntityManager database, UnitOfWorkRunner units) {
    readonly IEntityManager database = database;
    readonly UnitOfWorkRunner units = units;

    /// <summary>
    /// node as stored, with content but without vector
    /// </summary>
    /// <param name="id">number of the node</param>
    /// <param name="transaction">transaction to read in</param>
    /// <returns>the node and the name of its type, null values if it is not there</returns>
    public async Task<(Node Node, string Type)> Load(long id, Transaction transaction = null) {
        Node node = await database.Load<Node>(n => n.Id, n => n.TypeId, n => n.Name, n => n.ContentType, n => n.Content, n => n.Substance,
                                      n => n.SkipEmbedding, n => n.Status, n => n.Severity, n => n.Refinement, n => n.X, n => n.Y,
                                      n => n.OwnerId, n => n.Access, n => n.RootNodeId, n => n.Created, n => n.LastUpdate, n => n.OrganizationId)
                                  .Where(n => n.Id == id)
                                  .ExecuteEntityAsync(transaction);
        if (node == null)
            return (null, null);

        long typeId = node.TypeId;
        string type = await database.Load<NodeType>(t => t.Type).Where(t => t.Id == typeId).ExecuteScalarAsync<string>(transaction);
        return (node, type);
    }

    /// <summary>
    /// decides for one node again under a lock and writes it in one unit of work
    /// </summary>
    /// <param name="part">part of the package</param>
    /// <param name="node">node as it has to be written</param>
    /// <param name="type">name of its type</param>
    /// <returns>what was done</returns>
    /// <exception cref="InvalidOperationException">the number is taken or the node read back differs</exception>
    public Task<ImportAction> Write(string part, Node node, string type) {
        string package = NodeFingerprint.Of(node, type);
        long id = node.Id;

        return units.RunAsync(async work => {
            Transaction transaction = work.Transaction;
            await database.Update<Node>().Set(n => n.LastUpdate == n.LastUpdate).Where(n => n.Id == id).ExecuteAsync(transaction);
            (Node here, string hereType) = await Load(id, transaction);
            ImportedNode memory = await database.Load<ImportedNode>().Where(m => m.NodeId == id).ExecuteEntityAsync(transaction);
            ImportAction action = ImportDecision.Of(memory?.Fingerprint, here == null ? null : NodeFingerprint.Of(here, hereType), package);
            if (action is ImportAction.Adopt or ImportAction.Foreign)
                throw new InvalidOperationException("number taken");
            if (action is not (ImportAction.Create or ImportAction.Update or ImportAction.Refresh))
                return action;

            if (action != ImportAction.Refresh) {
                long typeId = await NodeTypeRows.ResolveOrCreate(database, type, transaction);
                if (action == ImportAction.Create)
                    await Insert(node, typeId, transaction);
                else await Update(here, node, typeId, transaction);

                (Node written, string writtenType) = await Load(id, transaction);
                if (written == null || NodeFingerprint.Of(written, writtenType) != package)
                    throw new InvalidOperationException("the node read back differs from the package");
                await work.RecordAsync(here, written);
            }

            await Remember(memory, part, node, package, transaction);
            return action;
        }, serializable: true);
    }

    Task Insert(Node node, long typeId, Transaction transaction) =>
        database.Insert<Node>()
                .Columns(n => n.Id, n => n.TypeId, n => n.Name, n => n.ContentType, n => n.Content, n => n.Substance, n => n.SkipEmbedding,
                    n => n.Status, n => n.Severity, n => n.Refinement, n => n.X, n => n.Y, n => n.OwnerId, n => n.Access, n => n.RootNodeId,
                    n => n.Created, n => n.LastUpdate, n => n.OrganizationId)
                .Values(node.Id, typeId, node.Name, node.ContentType, node.Content, node.Substance, node.SkipEmbedding,
                    node.Status, node.Severity, node.Refinement, node.X, node.Y, node.OwnerId, node.Access, node.RootNodeId,
                    node.Created, node.LastUpdate, node.OrganizationId)
                .ExecuteAsync(transaction);

    async Task Update(Node here, Node node, long typeId, Transaction transaction) {
        long id = node.Id;
        string name = node.Name, contentType = node.ContentType, substance = node.Substance, status = node.Status, refinement = node.Refinement;
        byte[] content = node.Content;
        bool skipEmbedding = node.SkipEmbedding;
        int? severity = node.Severity;
        double x = node.X, y = node.Y;
        long ownerId = node.OwnerId;
        NodeAccess access = node.Access;
        long? rootNodeId = node.RootNodeId, organizationId = node.OrganizationId;
        DateTime created = node.Created, lastUpdate = node.LastUpdate;

        await database.Update<Node>()
                      .Set(n => n.TypeId == typeId, n => n.Name == name, n => n.ContentType == contentType, n => n.Content == content,
                          n => n.Substance == substance, n => n.SkipEmbedding == skipEmbedding, n => n.Status == status,
                          n => n.Severity == severity, n => n.Refinement == refinement, n => n.X == x, n => n.Y == y,
                          n => n.OwnerId == ownerId, n => n.Access == access, n => n.RootNodeId == rootNodeId,
                          n => n.Created == created, n => n.LastUpdate == lastUpdate, n => n.OrganizationId == organizationId)
                      .Where(n => n.Id == id)
                      .ExecuteAsync(transaction);

        if (StalesVector(here, node))
            await database.Update<Node>().Set(n => n.Embedding == (float[])null).Where(n => n.Id == id).ExecuteAsync(transaction);
    }

    /// <summary>
    /// whether an update changes what the search vector was made from
    /// </summary>
    /// <param name="here">node as stored</param>
    /// <param name="node">node to be written</param>
    /// <returns>true if name, content, content type or search exclusion differ</returns>
    public static bool StalesVector(Node here, Node node) =>
        here.Name != node.Name || here.ContentType != node.ContentType || here.SkipEmbedding != node.SkipEmbedding
        || here.Content == null != (node.Content == null) || !(here.Content ?? []).SequenceEqual(node.Content ?? []);

    async Task Remember(ImportedNode memory, string part, Node node, string fingerprint, Transaction transaction) {
        long id = node.Id;
        if (memory != null) {
            await database.Update<ImportedNode>().Set(m => m.Fingerprint == fingerprint).Where(m => m.NodeId == id).ExecuteAsync(transaction);
            return;
        }

        await database.Insert<ImportedNode>()
                      .Columns(m => m.NodeId, m => m.Part, m => m.Created, m => m.Fingerprint)
                      .Values(id, part, node.Created, fingerprint)
                      .ExecuteAsync(transaction);
    }
}
