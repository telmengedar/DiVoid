using System.Security.Cryptography;
using Backend.Init;
using Backend.Models;
using Backend.Models.Guides;
using Backend.Models.Nodes;
using Backend.Services.Embeddings;
using Backend.Services.Nodes;
using Backend.Services.Onboarding;
using Backend.Services.Transactions;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Tokens;

namespace Backend.Services.Guides;

/// <summary>
/// copies the guides of a directory into the graph and updates the ones the instance did not change
/// </summary>
public class GuideImportService(IEntityManager database, UnitOfWorkRunner units, INodeService nodeService, IOnboardingService onboardingService, IEmbeddingCapability embeddingCapability, IEmbeddingModelGuard modelGuard, ILogger<GuideImportService> logger) {
    const string ManifestFile = "manifest.json";
    const string ContentType = "text/markdown; charset=utf-8";
    const long NoUser = 0;

    readonly IEntityManager database = database;
    readonly UnitOfWorkRunner units = units;
    readonly INodeService nodeService = nodeService;
    readonly IOnboardingService onboardingService = onboardingService;
    readonly IEmbeddingCapability embeddingCapability = embeddingCapability;
    readonly IEmbeddingModelGuard modelGuard = modelGuard;
    readonly ILogger<GuideImportService> logger = logger;

    /// <summary>
    /// imports the guides listed in the manifest of a directory
    /// </summary>
    /// <param name="directory">directory holding the manifest and the guide files</param>
    /// <param name="ct">cancellation token</param>
    public async Task RunAsync(string directory, CancellationToken ct = default) {
        GuideDefinition[] guides = Json.Read<GuideDefinition[]>(await File.ReadAllTextAsync(Path.Combine(directory, ManifestFile), ct));
        if (guides.Count(g => g.Onboarding) != 1)
            throw new ArgumentException($"'{ManifestFile}' has to mark exactly one guide as onboarding");

        Dictionary<string, byte[]> texts = [];
        foreach (GuideDefinition guide in guides)
            texts[guide.Key] = await File.ReadAllBytesAsync(Path.Combine(directory, guide.File), ct);

        if (embeddingCapability.IsEnabled && embeddingCapability.Producer != null) {
            await modelGuard.EnsureAsync(embeddingCapability.Producer.Model);
            await embeddingCapability.Producer.PrepareAsync(ct);
        }

        GuideDefinition onboarding = guides.Single(g => g.Onboarding);
        long onboardingId = await Import(onboarding, texts[onboarding.Key], null, ct);
        await ChooseOnboardingPage(onboardingId);

        foreach (GuideDefinition guide in guides.Where(g => !g.Onboarding))
            await Import(guide, texts[guide.Key], onboardingId, ct);
    }

    async Task<long> Import(GuideDefinition guide, byte[] text, long? onboardingId, CancellationToken ct) {
        (long nodeId, string written) = await Write(guide, text, onboardingId, ct);
        if (written != null)
            logger.LogInformation("event=guides.{Written} key={Key} nodeId={NodeId}", written, guide.Key, nodeId);
        return nodeId;
    }

    Task<(long NodeId, string Written)> Write(GuideDefinition guide, byte[] text, long? onboardingId, CancellationToken ct) => units.RunAsync<(long, string)>(async work => {
        await SchemaLock.AcquireAsync(database, work.Transaction);
        List<GuideRecord> records = await LoadRecords(work.Transaction);
        GuideRecord record = records.Find(r => r.Key == guide.Key);
        string fingerprint = Fingerprint(text);
        if (record?.Fingerprint == fingerprint)
            return (record.NodeId, null);

        string written = "updated";
        if (record == null) {
            record = new() { Key = guide.Key, NodeId = await Create(guide, onboardingId, work) };
            records.Add(record);
            written = "created";
        } else if (!await IsAsWritten(guide, record, work.Transaction)) {
            return (record.NodeId, null);
        }

        await nodeService.ReplaceContent(record.NodeId, ContentType, text, NoUser, true, work, ct);
        record.Fingerprint = fingerprint;
        await SaveRecords(records, work.Transaction);
        return (record.NodeId, written);
    }, serializable: false, ct);

    async Task<long> Create(GuideDefinition guide, long? onboardingId, UnitOfWork work) {
        NodeDetails node = new() {
            Name = guide.Name,
            Type = guide.Type,
            Access = guide.Onboarding ? NodeAccess.Read : null,
            Links = onboardingId.HasValue && await Exists(onboardingId.Value, work.Transaction) ? [onboardingId.Value] : []
        };
        return await nodeService.Insert(node, NoUser, true, work);
    }

    async Task<bool> IsAsWritten(GuideDefinition guide, GuideRecord record, Transaction transaction) {
        long locked = await database.Update<Node>()
                                    .Set(n => n.LastUpdate == n.LastUpdate)
                                    .Where(n => n.Id == record.NodeId)
                                    .ExecuteAsync(transaction);
        if (locked == 0) {
            logger.LogInformation("event=guides.kept key={Key} nodeId={NodeId} reason=deleted", guide.Key, record.NodeId);
            return false;
        }

        Node node = await database.Load<Node>(n => n.Content)
                                  .Where(n => n.Id == record.NodeId)
                                  .ExecuteEntityAsync(transaction);
        if (Fingerprint(node.Content ?? []) == record.Fingerprint)
            return true;

        logger.LogWarning("event=guides.kept key={Key} nodeId={NodeId} reason=changed_by_instance newerVersion={File}", guide.Key, record.NodeId, guide.File);
        return false;
    }

    async Task ChooseOnboardingPage(long nodeId) {
        long chosen = await database.Load<Metadata>(DB.Count())
                                    .Where(m => m.Name == MetadataKeys.OnboardingNode)
                                    .ExecuteScalarAsync<long>();
        if (chosen == 0 && await Exists(nodeId, null))
            await onboardingService.SetPageNode(nodeId);
    }

    async Task<bool> Exists(long nodeId, Transaction transaction) => await database.Load<Node>(DB.Count())
                                                                                   .Where(n => n.Id == nodeId)
                                                                                   .ExecuteScalarAsync<long>(transaction) > 0;

    async Task<List<GuideRecord>> LoadRecords(Transaction transaction) {
        Metadata stored = await database.Load<Metadata>()
                                        .Where(m => m.Name == MetadataKeys.ImportedGuides)
                                        .ExecuteEntityAsync(transaction);
        return stored == null ? [] : [.. Json.Read<GuideRecord[]>(stored.Value)];
    }

    async Task SaveRecords(List<GuideRecord> records, Transaction transaction) {
        string value = Json.WriteString(records);
        long updated = await database.Update<Metadata>()
                                     .Set(m => m.Value == value)
                                     .Where(m => m.Name == MetadataKeys.ImportedGuides)
                                     .ExecuteAsync(transaction);
        if (updated == 0)
            await database.Insert<Metadata>()
                          .Columns(m => m.Name, m => m.Value)
                          .Values(MetadataKeys.ImportedGuides, value)
                          .ExecuteAsync(transaction);
    }

    static string Fingerprint(byte[] text) => Convert.ToHexString(SHA256.HashData(text));
}
