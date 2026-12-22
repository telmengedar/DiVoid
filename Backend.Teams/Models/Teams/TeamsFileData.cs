using Backend.Models.Messages;

namespace Backend.Models.Teams;

/// <summary>Private frozen file, route, consent and provider state for one outbound operation.</summary>
internal sealed class TeamsFileData {
    /// <summary>The private file.</summary>
    public MessageFileDescriptor File { get; set; }

    /// <summary>The private chunks.</summary>
    public int Chunks { get; set; }

    /// <summary>The private description.</summary>
    public string Description { get; set; }

    /// <summary>The private route.</summary>
    public TeamsSend Route { get; set; }

    /// <summary>The private actor id.</summary>
    public string ActorId { get; set; }

    /// <summary>The private aad id.</summary>
    public string AadId { get; set; }

    /// <summary>The private context.</summary>
    public string Context { get; set; }

    /// <summary>The private consent payload.</summary>
    public string ConsentPayload { get; set; }

    /// <summary>The private consent payload hash.</summary>
    public string ConsentPayloadHash { get; set; }

    /// <summary>The private consent card activity id.</summary>
    public string ConsentCardActivityId { get; set; }

    /// <summary>The private final activity id.</summary>
    public string FinalActivityId { get; set; }

    /// <summary>The private upload confirmed.</summary>
    public bool UploadConfirmed { get; set; }

    /// <summary>The private upload url.</summary>
    public string UploadUrl { get; set; }

    /// <summary>The private content url.</summary>
    public string ContentUrl { get; set; }

    /// <summary>The private unique id.</summary>
    public string UniqueId { get; set; }

    /// <summary>The private provider name.</summary>
    public string ProviderName { get; set; }

    /// <summary>The private file type.</summary>
    public string FileType { get; set; }

    /// <summary>The private file tenant id.</summary>
    public string FileTenantId { get; set; }

    /// <summary>The private early callback.</summary>
    public string EarlyCallback { get; set; }

    /// <summary>The private error stage.</summary>
    public string ErrorStage { get; set; }

    /// <summary>The private error code.</summary>
    public string ErrorCode { get; set; }
}
