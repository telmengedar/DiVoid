namespace Backend.Services.OperatorLists;

/// <summary>What reading an operator list found.</summary>
public enum OperatorListState {
    /// <summary>No node counts.</summary>
    Absent,

    /// <summary>More than one node counts, or the one which counts is not text or too large.</summary>
    Unusable,

    /// <summary>Exactly one node counts and its lines are readable.</summary>
    Present
}
