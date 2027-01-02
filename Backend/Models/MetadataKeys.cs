namespace Backend.Models;

/// <summary>
/// registry of the core's own <see cref="Metadata"/> names; each is <c>feature.item</c>, holds text and is written only by its owner
/// </summary>
public static class MetadataKeys {

    /// <summary>
    /// owner: embedding model guard. the model that produced every non-null <c>node.embedding</c>, as the producer's model identity
    /// </summary>
    public const string EmbeddingModel = "embedding.model";

    /// <summary>
    /// owner: onboarding service. id of the node whose content is the onboarding page
    /// </summary>
    public const string OnboardingNode = "onboarding.node";

    /// <summary>
    /// owner: guide import. json array of <see cref="Guides.GuideRecord"/>, one per imported guide
    /// </summary>
    public const string ImportedGuides = "guides.imported";

    /// <summary>
    /// owner: import target. json of <see cref="Imports.ImportTargetMark"/>; present on a database which accepts imports
    /// </summary>
    public const string ImportTarget = "import.target";

    /// <summary>
    /// owner: import memory. json array of <see cref="Imports.ImportedPart"/>, the last release of every imported part
    /// </summary>
    public const string ImportedParts = "import.parts";
}
