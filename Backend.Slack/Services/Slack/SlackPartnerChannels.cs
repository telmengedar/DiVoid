using System.Text;
using Backend.Models.Nodes;
using Backend.Services.Embeddings;
using Backend.Services.Users;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;

namespace Backend.Services.Slack;

/// <inheritdoc />
public sealed class SlackPartnerChannels : ISlackPartnerChannels {
    const string NodeTypeName = "slack-partner-channels";
    const int MaximumBytes = 8 * 1024;
    readonly IEntityManager database;
    readonly IUserService users;
    readonly SlackOptions options;

    /// <summary>Creates the partner list reader.</summary>
    /// <param name="database">The application database.</param>
    /// <param name="users">The core permission check.</param>
    /// <param name="options">The configured list owner.</param>
    public SlackPartnerChannels(IEntityManager database, IUserService users, SlackOptions options) {
        this.database = database;
        this.users = users;
        this.options = options;
    }

    /// <inheritdoc />
    public async Task<bool> IsListedAsync(string channel) {
        if (options.PartnerListOwnerId is not long owner)
            return false;
        NodeAccess others = NodeAccess.Write | NodeAccess.OrgWrite;
        List<Node> lists = new();
        await foreach (Node node in database.Load<Node>(node => node.ContentType, node => node.Content)
            .Join<NodeType>((node, type) => node.TypeId == type.Id, "partnerType")
            .Where((node, type) => type.Type == NodeTypeName && node.OwnerId == owner && (node.Access & others) == 0)
            .Limit(2).ExecuteEntitiesAsync())
            lists.Add(node);
        if (lists.Count != 1 || lists[0].Content is not { Length: <= MaximumBytes } content || !TextContentTypePredicate.IsText(lists[0].ContentType))
            return false;
        return Encoding.UTF8.GetString(content).Split('\n').Any(line => line.Trim(' ', '\t', '\r') == channel);
    }

    /// <inheritdoc />
    public async Task<bool> MayBeChangedByAsync(long recipientId, Transaction transaction) =>
        recipientId == options.PartnerListOwnerId || await users.HoldsAdminPermission(recipientId, transaction);
}
