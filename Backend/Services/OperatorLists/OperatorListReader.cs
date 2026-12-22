using System.Text;
using Backend.Models.Nodes;
using Backend.Services.Embeddings;
using Backend.Services.Users;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Fields;

namespace Backend.Services.OperatorLists;

/// <inheritdoc />
public sealed class OperatorListReader : IOperatorListReader {
    const int MaximumBytes = 8 * 1024;
    readonly IEntityManager database;
    readonly IUserService users;

    /// <summary>Creates the operator list reader.</summary>
    /// <param name="database">The application database.</param>
    /// <param name="users">The core permission check.</param>
    public OperatorListReader(IEntityManager database, IUserService users) {
        this.database = database;
        this.users = users;
    }

    /// <inheritdoc />
    public async Task<(OperatorListState State, string[] Lines)> ReadAsync(string nodeType, Transaction transaction = null) {
        long[] administrators = await users.ListAdminAccounts(transaction);
        if (administrators.Length == 0)
            return (OperatorListState.Absent, []);
        NodeAccess others = NodeAccess.Write | NodeAccess.OrgWrite;
        List<Node> lists = new();
        await foreach (Node node in database.Load<Node>(node => node.ContentType, node => node.Content)
            .Join<NodeType>((node, type) => node.TypeId == type.Id, "listType")
            .Where((node, type) => type.Type == nodeType && node.OwnerId.In(administrators) && (node.Access & others) == 0 && node.Content != null)
            .Limit(2).ExecuteEntitiesAsync(transaction))
            lists.Add(node);
        if (lists.Count == 0)
            return (OperatorListState.Absent, []);
        if (lists.Count > 1 || lists[0].Content.Length > MaximumBytes || !TextContentTypePredicate.IsText(lists[0].ContentType))
            return (OperatorListState.Unusable, []);
        string[] lines = Encoding.UTF8.GetString(lists[0].Content).Split('\n')
            .Select(line => line.Trim(' ', '\t', '\r'))
            .Where(line => line.Length > 0)
            .ToArray();
        return (OperatorListState.Present, lines);
    }
}
