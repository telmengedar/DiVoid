using System;
using System.IO;
using System.Threading.Tasks;
using Pooshit.Json;

namespace Backend.Services.Settings;

/// <summary>
/// value an administrator changes while the service runs, declared by the feature which uses it
/// </summary>
public abstract class Setting {

    /// <summary>
    /// name of the setting as <c>feature.item</c>, unique among the <see cref="Models.Metadata"/> names
    /// </summary>
    public abstract string Name { get; }

    /// <summary>
    /// one sentence telling an administrator what the setting does
    /// </summary>
    public abstract string Description { get; }

    /// <summary>
    /// reads a stored value
    /// </summary>
    /// <param name="stored">text in the database</param>
    /// <returns>the typed value</returns>
    /// <exception cref="InvalidDataException">the text does not hold a value of this setting</exception>
    public abstract object Read(string stored);

    /// <summary>
    /// checks a value given by a caller and formats it for storing
    /// </summary>
    /// <param name="value">value as read from json without a target type</param>
    /// <returns>text to store</returns>
    /// <exception cref="ArgumentException">the value is not acceptable</exception>
    public abstract Task<string> Format(object value);
}

/// <summary>
/// setting whose value is of type <typeparamref name="T"/>
/// </summary>
/// <typeparam name="T">type of the value</typeparam>
public abstract class Setting<T> : Setting where T : class {

    /// <inheritdoc />
    public sealed override object Read(string stored) {
        try {
            return Parse(Json.Read(stored));
        } catch (Exception exception) {
            throw new InvalidDataException($"The stored value of setting '{Name}' can not be read.", exception);
        }
    }

    /// <inheritdoc />
    public sealed override async Task<string> Format(object value) {
        T parsed = Parse(value);
        await Verify(parsed);
        return Json.WriteString(parsed, JsonOptions.RestApi);
    }

    /// <summary>
    /// converts a value read from json, checking its form only
    /// </summary>
    /// <param name="value">value as read from json without a target type</param>
    /// <returns>the typed value</returns>
    /// <exception cref="ArgumentException">the value has the wrong form</exception>
    protected abstract T Parse(object value);

    /// <summary>
    /// checks a value against the data it refers to, before it is stored
    /// </summary>
    /// <param name="value">value of the right form</param>
    /// <returns>task to await</returns>
    /// <exception cref="ArgumentException">the value refers to something unusable</exception>
    protected abstract Task Verify(T value);
}
