using System.Threading;
using Backend.Models.Nodes;
using Backend.Services.Transactions;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.AspNetCore.Services.Formatters.DataStream;
using Pooshit.AspNetCore.Services.Patches;

namespace Backend.Services.Nodes;

/// <summary>
/// interface for service managing nodes
/// </summary>
public interface INodeService
{

    /// <summary>
    /// creates a new <see cref="Node"/>
    /// </summary>
    /// <param name="node">node to create</param>
    /// <param name="callerId">DiVoid user-id of the authenticated caller; becomes the node's OwnerId</param>
    /// <param name="isAdmin">Whether the caller has effective administrator access.</param>
    /// <param name="ct">ends the wait and the write when the caller is gone</param>
    /// <returns>created node</returns>
    Task<NodeDetails> CreateNode(NodeDetails node, long callerId, bool isAdmin = false, CancellationToken ct = default);

    /// <summary>
    /// creates a node as part of a unit of work of the caller
    /// </summary>
    /// <param name="node">node to create; its organization is inherited from the caller</param>
    /// <param name="callerId">DiVoid user-id which becomes the node's OwnerId</param>
    /// <param name="isAdmin">true when the caller holds the admin permission</param>
    /// <param name="work">unit of work the node is written in</param>
    /// <returns>id of the created node</returns>
    Task<long> Insert(NodeDetails node, long callerId, bool isAdmin, UnitOfWork work);

    /// <summary>
    /// get a node by id
    /// </summary>
    /// <param name="nodeId">id of node to get</param>
    /// <param name="callerId">DiVoid user-id of the caller; used for per-node access check</param>
    /// <param name="isAdmin">true when the caller holds the admin permission</param>
    /// <returns><see cref="NodeDetails"/></returns>
    Task<NodeDetails> GetNodeById(long nodeId, long callerId, bool isAdmin);

    /// <summary>
    /// lists existing nodes
    /// </summary>
    /// <param name="filter">filter to apply</param>
    /// <param name="callerId">DiVoid user-id of the caller; used for visibility predicate</param>
    /// <param name="isAdmin">true when the caller holds the admin permission</param>
    /// <param name="ct">cancellation token bound to the HTTP request lifetime</param>
    /// <returns>page of nodes matching filter</returns>
    Task<AsyncPageResponseWriter<NodeDetails>> ListPaged(NodeFilter filter, long callerId, bool isAdmin, CancellationToken ct = default);

    /// <summary>
    /// lists nodes reachable via a graph path expression
    /// </summary>
    /// <param name="filter">path filter with the raw path string and paging parameters</param>
    /// <param name="callerId">DiVoid user-id of the caller; used for visibility predicate on the terminal hop</param>
    /// <param name="isAdmin">true when the caller holds the admin permission</param>
    /// <param name="ct">cancellation token from the HTTP request</param>
    /// <returns>page of terminal-hop nodes</returns>
    Task<AsyncPageResponseWriter<NodeDetails>> ListPagedByPath(NodePathFilter filter, long callerId, bool isAdmin, CancellationToken ct);

    /// <summary>
    /// get data of a node
    /// </summary>
    /// <param name="nodeId">id of node</param>
    /// <param name="callerId">DiVoid user-id of the caller; used for per-node access check</param>
    /// <param name="isAdmin">true when the caller holds the admin permission</param>
    /// <returns>content type and data of node</returns>
    Task<(string, Stream)> GetNodeData(long nodeId, long callerId, bool isAdmin);

    /// <summary>
    /// patches data of a node.
    /// on Postgres, a patch that touches <c>/name</c> also regenerates the node's embedding
    /// inside the same transaction (new name + current content composition).
    /// </summary>
    /// <param name="nodeId">id of node to patch</param>
    /// <param name="patches">patches to apply</param>
    /// <param name="callerId">DiVoid user-id of the caller; used for per-node and per-property access checks</param>
    /// <param name="isAdmin">true when the caller holds the admin permission</param>
    /// <param name="ct">cancellation token</param>
    /// <returns>patched node</returns>
    Task<NodeDetails> Patch(long nodeId, PatchOperation[] patches, long callerId, bool isAdmin, CancellationToken ct);

    /// <summary>
    /// uploads data for a node.
    /// on Postgres: also (re)generates a vector embedding from the node's name plus the
    /// new content (or name alone if content is non-text/empty; null only if both are empty).
    /// on SQLite: content is written; embedding is not touched.
    /// </summary>
    /// <param name="nodeId">id of node for which to upload data</param>
    /// <param name="contentType">content type of data</param>
    /// <param name="data">data to upload</param>
    /// <param name="callerId">DiVoid user-id of the caller; used for per-node access check</param>
    /// <param name="isAdmin">true when the caller holds the admin permission</param>
    /// <param name="ct">cancellation token</param>
    /// <exception cref="Pooshit.AspNetCore.Services.Errors.Exceptions.NotFoundException{Node}">
    /// thrown when the node does not exist or is not writable by the caller (→ 404).
    /// </exception>
    /// <exception cref="ArgumentException">
    /// thrown when the content type is not a single media type in printable ASCII (→ 400).
    /// </exception>
    Task UploadContent(long nodeId, string contentType, Stream data, long callerId, bool isAdmin, CancellationToken ct = default);

    /// <summary>
    /// writes the content of a node as part of a unit of work of the caller, regenerating the embedding
    /// </summary>
    /// <param name="nodeId">id of node for which to write data</param>
    /// <param name="contentType">content type of data</param>
    /// <param name="content">data to write</param>
    /// <param name="callerId">DiVoid user-id of the caller; used for per-node access check</param>
    /// <param name="isAdmin">true when the caller holds the admin permission</param>
    /// <param name="work">unit of work the content is written in</param>
    /// <param name="ct">cancellation token</param>
    Task ReplaceContent(long nodeId, string contentType, byte[] content, long callerId, bool isAdmin, UnitOfWork work, CancellationToken ct = default);

    /// <summary>
    /// applies an ordered set of range replacements to a node's existing text content and
    /// persists the result, regenerating the embedding (on Postgres) in the same transaction.
    /// all edits are addressed against the content as read; the node's content type is unchanged.
    /// </summary>
    /// <param name="nodeId">id of the node whose content is edited</param>
    /// <param name="edits">ordered range replacements to apply</param>
    /// <param name="callerId">DiVoid user-id of the caller; write required on the node</param>
    /// <param name="isAdmin">true when the caller holds the admin permission</param>
    /// <param name="ct">cancellation token</param>
    /// <returns>the updated node</returns>
    /// <exception cref="Pooshit.AspNetCore.Services.Errors.Exceptions.NotFoundException{Node}">
    /// thrown when the node does not exist, is not writable by the caller, is not readable while an edit
    /// states expected text, or has no content (→ 404).
    /// </exception>
    /// <exception cref="ArgumentException">
    /// thrown when the content is not text, is not valid UTF-8, its stored content type cannot be
    /// served, the edits are empty, out of bounds, or overlapping, or stored text differs from
    /// expected text (→ 400).
    /// </exception>
    Task<NodeDetails> PatchContent(long nodeId, ContentEdit[] edits, long callerId, bool isAdmin, CancellationToken ct);

    /// <summary>
    /// lists link adjacency rows where either endpoint is in <paramref name="ids"/>.
    /// used by the workspace viewport to fetch edges incident to visible nodes in a single round-trip.
    /// </summary>
    /// <param name="ids">node ids whose incident links are requested</param>
    /// <param name="filter">paging/sort filter</param>
    /// <param name="ct">cancellation token</param>
    /// <param name="callerId">The authenticated local user identifier.</param>
    /// <param name="isAdmin">Whether the caller has effective administrator access.</param>
    /// <returns>page of link adjacency pairs</returns>
    Task<AsyncPageResponseWriter<NodeLink>> ListLinks(long[] ids, ListFilter filter, long callerId, bool isAdmin, CancellationToken ct);

    /// <summary>
    /// lists all node types that are currently in use (i.e. have at least one referencing node),
    /// ordered by count descending then type name ascending.
    /// returns an empty result for a graph with no nodes.
    /// </summary>
    /// <param name="ct">cancellation token bound to the HTTP request lifetime</param>
    /// <param name="callerId">The authenticated local user identifier.</param>
    /// <param name="isAdmin">Whether the caller has effective administrator access.</param>
    /// <returns>page envelope of type-catalog rows; <c>continue</c> is always null</returns>
    Task<AsyncPageResponseWriter<TypeListItem>> ListTypes(long callerId, bool isAdmin, CancellationToken ct = default);

    /// <summary>
    /// deletes an existing node
    /// </summary>
    /// <param name="nodeId">id of node to delete</param>
    /// <param name="callerId">DiVoid user-id of the caller; used for per-node access check</param>
    /// <param name="isAdmin">true when the caller holds the admin permission</param>
    /// <param name="ct">ends the wait and the write when the caller is gone</param>
    Task Delete(long nodeId, long callerId, bool isAdmin, CancellationToken ct = default);

    /// <summary>
    /// links nodes. if the pair is already linked (either direction), this is an idempotent
    /// no-op (bug #702) — <paramref name="linkType"/>/<paramref name="context"/> apply only to
    /// newly-inserted edges and are silently dropped on an existing pair.
    /// </summary>
    /// <param name="sourceNodeId">id of first node</param>
    /// <param name="targetNodeId">id of second node</param>
    /// <param name="callerId">DiVoid user-id of the caller; write required on source node</param>
    /// <param name="isAdmin">true when the caller holds the admin permission</param>
    /// <param name="linkType">direction semantics for a newly-created edge; defaults to <see cref="Models.Nodes.LinkType.None"/> (undirected)</param>
    /// <param name="context">optional free-text label for a newly-created edge, read source→target; defaults to null</param>
    /// <param name="ct">ends the wait and the write when the caller is gone</param>
    Task LinkNodes(long sourceNodeId, long targetNodeId, long callerId, bool isAdmin, LinkType linkType = LinkType.None, string context = null, CancellationToken ct = default);

    /// <summary>
    /// removes a link between nodes
    /// </summary>
    /// <param name="sourceNodeId">id of first node</param>
    /// <param name="targetNodeId">id of second node</param>
    /// <param name="callerId">DiVoid user-id of the caller; write required on source node</param>
    /// <param name="isAdmin">true when the caller holds the admin permission</param>
    /// <param name="ct">ends the wait and the write when the caller is gone</param>
    Task UnlinkNodes(long sourceNodeId, long targetNodeId, long callerId, bool isAdmin, CancellationToken ct = default);

    /// <summary>
    /// patches an existing link's <see cref="Models.Nodes.NodeLink.LinkType"/>/<see cref="Models.Nodes.NodeLink.Context"/>,
    /// addressed the same way as <see cref="UnlinkNodes"/>
    /// </summary>
    /// <param name="sourceNodeId">id of first node</param>
    /// <param name="targetNodeId">id of second node</param>
    /// <param name="patches">patches to apply; only <c>LinkType</c>/<c>Context</c> are <c>[AllowPatch]</c></param>
    /// <param name="callerId">DiVoid user-id of the caller; write required on source node</param>
    /// <param name="isAdmin">true when the caller holds the admin permission</param>
    /// <param name="ct">cancellation token bound to the HTTP request lifetime</param>
    /// <returns>the patched link, in its actual stored orientation</returns>
    /// <exception cref="Pooshit.AspNetCore.Services.Errors.Exceptions.NotFoundException{Node}">
    /// thrown when <paramref name="sourceNodeId"/> does not exist or is not writable by the caller (→ 404).
    /// </exception>
    /// <exception cref="Pooshit.AspNetCore.Services.Errors.Exceptions.NotFoundException{NodeLink}">
    /// thrown when no edge exists between the two nodes in either orientation (→ 404).
    /// </exception>
    Task<NodeLink> PatchLink(long sourceNodeId, long targetNodeId, PatchOperation[] patches, long callerId, bool isAdmin, CancellationToken ct);

    /// <summary>
    /// resolves a node-id to the auth user-id of the user whose
    /// <see cref="Backend.Models.Users.User.HomeNodeId"/> equals <paramref name="nodeId"/>.
    ///
    /// the relation is treated as 1:1; if two user records share the same
    /// <c>HomeNodeId</c> one is returned arbitrarily.
    /// </summary>
    /// <param name="nodeId">id of the node to resolve</param>
    /// <param name="callerId">The authenticated local user identifier.</param>
    /// <param name="isAdmin">Whether the caller has effective administrator access.</param>
    /// <returns>auth user-id of the user bound to this node</returns>
    /// <exception cref="Pooshit.AspNetCore.Services.Errors.Exceptions.NotFoundException{User}">
    /// thrown when no <c>divoid_user</c> row has <c>HomeNodeId == nodeId</c>.
    /// maps to HTTP 404 via the existing error-handler middleware.
    /// </exception>
    Task<long> GetUserIdForNode(long nodeId, long callerId, bool isAdmin);

    /// <summary>registers a node subscription</summary>
    /// <param name="hook">subscription tuple</param>
    /// <param name="callerId">authenticated user id</param>
    /// <param name="isAdmin">admin permission</param>
    /// <param name="ct">ends the wait and the write when the caller is gone</param>
    /// <returns>registered subscription</returns>
    Task<NodeHook> RegisterHook(NodeHook hook, long callerId, bool isAdmin, CancellationToken ct = default);

    /// <summary>lists a user's subscriptions</summary>
    /// <param name="nodeId">optional watched node filter</param>
    /// <param name="userId">optional recipient; defaults to caller</param>
    /// <param name="callerId">authenticated user id</param>
    /// <param name="isAdmin">admin permission</param>
    /// <returns>subscriptions</returns>
    Task<NodeHook[]> ListHooks(long? nodeId, long? userId, long callerId, bool isAdmin);

    /// <summary>removes a subscription</summary>
    /// <param name="hook">subscription tuple</param>
    /// <param name="callerId">authenticated user id</param>
    /// <param name="isAdmin">admin permission</param>
    /// <param name="ct">ends the wait and the write when the caller is gone</param>
    Task DeleteHook(NodeHook hook, long callerId, bool isAdmin, CancellationToken ct = default);

    /// <summary>positions a node still at the origin</summary>
    /// <param name="nodeId">node id</param>
    /// <param name="x">new horizontal position</param>
    /// <param name="y">new vertical position</param>
    /// <param name="ct">cancellation token</param>
    Task PositionUnpositionedNode(long nodeId, double x, double y, CancellationToken ct);
}
