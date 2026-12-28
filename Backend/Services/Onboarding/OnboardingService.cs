using System.Globalization;
using Backend.Extensions;
using Backend.Models;
using Backend.Models.Nodes;
using Backend.Services.Embeddings;
using Pooshit.AspNetCore.Services.Errors.Exceptions;
using Pooshit.Ocelot.Entities;

namespace Backend.Services.Onboarding;

/// <inheritdoc />
public class OnboardingService(IEntityManager database) : IOnboardingService {
    const NodeAccess OtherWriters = NodeAccess.Write | NodeAccess.OrgWrite;

    /// <inheritdoc />
    public async Task<byte[]> GetPage() {
        Metadata choice = await database.Load<Metadata>()
                                        .Where(m => m.Name == MetadataKeys.OnboardingNode)
                                        .ExecuteEntityAsync();
        if (choice == null)
            throw NoPage();

        long nodeId = long.Parse(choice.Value, CultureInfo.InvariantCulture);
        Node node = await database.Load<Node>(n => n.Access, n => n.ContentType, n => n.Content)
                                  .Where(n => n.Id == nodeId)
                                  .ExecuteEntityAsync();

        if (node == null || (node.Access & OtherWriters) != 0 || !TextContentTypePredicate.IsText(node.ContentType))
            throw NoPage();

        return node.Content;
    }

    /// <inheritdoc />
    public async Task SetPageNode(long nodeId) {
        Node node = await database.Load<Node>(n => n.Access)
                                  .Where(n => n.Id == nodeId)
                                  .ExecuteEntityAsync();
        if (node == null)
            throw new NotFoundException<Node>(nodeId);
        if ((node.Access & OtherWriters) != 0)
            throw new ArgumentException($"Node '{nodeId}' is writable by everybody or the organization. The onboarding page may only be writable by its owner and admins.");

        await database.ReplaceMetadata(MetadataKeys.OnboardingNode, nodeId.ToString(CultureInfo.InvariantCulture));
    }

    static NotFoundException<Node> NoPage() => new("onboarding", "There is no onboarding page");
}
