namespace Backend.Services.Teams;

/// <summary>Unvalidated token payload comparisons containing no provider values.</summary>
internal sealed record TeamsFileTokenProfile(string TokenProfile = "unreadable", string AudienceKind = "unknown",
    bool? AudienceResourceMatches = null, bool? AudienceHostMatches = null, bool? TokenTenantMatchesSelected = null,
    bool? TokenClientMatchesBot = null, bool? RolesPresent = null);
