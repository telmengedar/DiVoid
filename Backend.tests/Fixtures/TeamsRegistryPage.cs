namespace Backend.tests.Fixtures;

/// <summary>A standard registry response.</summary>
public sealed class TeamsRegistryPage<T> {
    /// <summary>The selected public rows.</summary>
    public T[] Result { get; set; } = [];

    /// <summary>The scoped count.</summary>
    public long Total { get; set; }

    /// <summary>The next offset, absent at exhaustion.</summary>
    public int? Continue { get; set; }
}
