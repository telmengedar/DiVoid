using System;

namespace Backend.Extensions;

/// <summary>
/// the values a request may send for a boolean field
/// </summary>
public static class BooleanValue {

    /// <summary>
    /// determines whether a value clearly means true or false
    /// </summary>
    /// <param name="value">raw value of a request</param>
    /// <returns>true for a boolean and for the texts 'true' and 'false' in any casing</returns>
    public static bool Matches(object value) =>
        value is bool || value is string text && (text.Equals("true", StringComparison.OrdinalIgnoreCase) || text.Equals("false", StringComparison.OrdinalIgnoreCase));
}
