namespace Backend.Services.Teams;

/// <summary>Selected upstream error metadata for one asynchronous native attempt.</summary>
sealed class TeamsSendObservation {
    internal static readonly AsyncLocal<TeamsSendObservation> Current = new();
    internal int? Status { get; set; }
    internal string Code { get; set; }
}
