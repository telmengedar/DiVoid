using Pooshit.Ocelot.Clients;

namespace Backend.Services.OperatorLists;

/// <summary>Reads the lists which only an administrator can establish in the graph.</summary>
public interface IOperatorListReader {
    /// <summary>
    /// Reads the list of a node type. A node counts when it has content, its owner is an enabled user whose account
    /// holds administrator permission, and neither everyone nor the organization can write it.
    /// </summary>
    /// <param name="nodeType">The node type of the list.</param>
    /// <param name="transaction">The transaction to read in, if any.</param>
    /// <returns>The state and the lines without surrounding blanks and empty lines; no lines unless the list is present.</returns>
    Task<(OperatorListState State, string[] Lines)> ReadAsync(string nodeType, Transaction transaction = null);
}
