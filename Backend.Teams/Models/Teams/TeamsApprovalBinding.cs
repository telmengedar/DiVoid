namespace Backend.Models.Teams;

/// <summary>The private immutable purpose and native destination snapshot.</summary>
internal sealed class TeamsApprovalBinding {
    public string RealmId { get; set; }
    public string IssuerBindingId { get; set; }
    public string IssuerBindingRevision { get; set; }
    public string ApproverBindingId { get; set; }
    public string ApproverBindingRevision { get; set; }
    public string TenantId { get; set; }
    public string BotAppId { get; set; }
    public string CredentialTenant { get; set; }
    public string BotId { get; set; }
    public string FromId { get; set; }
    public string AadObjectId { get; set; }
    public string ConversationId { get; set; }
    public string ServiceUrl { get; set; }
    public string TargetKey { get; set; }
    public long RegistrarUserId { get; set; }
    public long RegistrarApiKeyId { get; set; }
    public long VerifierUserId { get; set; }
    public long VerifierApiKeyId { get; set; }
    public long HandlerUserId { get; set; }
    public long HandlerApiKeyId { get; set; }
}
