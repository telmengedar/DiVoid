using System;

namespace Backend.Formatters;

/// <summary>
/// field of a request body which its target type does not have
/// </summary>
/// <param name="Path">location of the field in the body</param>
/// <param name="Target">type of the object holding the field</param>
/// <param name="Name">name as it was sent, cut off when overlong</param>
public record UnknownRequestField(string Path, Type Target, string Name);
