using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using Backend.Extensions;
using Pooshit.Json.Models;
using Pooshit.Reflection;
using Model = Pooshit.Json.Models.Model;

namespace Backend.Formatters;

/// <summary>
/// checks the fields of a json document against the type it is read into
/// </summary>
public static class RequestFieldCheck {
    const int NameLength = 64;

    /// <summary>
    /// lists the unknown fields of a document and refuses unclear boolean values, following nested objects and arrays of declared types
    /// </summary>
    /// <param name="document">document read without a target type</param>
    /// <param name="type">type the document is read into</param>
    /// <returns>unknown fields in document order</returns>
    /// <exception cref="ArgumentException">
    /// Thrown when a boolean field holds a value which is neither true nor false. Mapped to HTTP 400 by
    /// <see cref="Backend.Errors.ArgumentExceptionHandler"/>.
    /// </exception>
    public static List<UnknownRequestField> Check(object document, Type type) {
        List<UnknownRequestField> unknown = [];
        Visit(document, type, "", unknown);
        return unknown;
    }

    static UnknownRequestField Unknown(string path, Type type, string name) {
        string shown = name.Length > NameLength ? name.Truncate(NameLength) + "..." : name;
        return new(Join(path, shown), type, shown);
    }

    static string Join(string path, string name) => path.Length == 0 ? name : $"{path}.{name}";

    static void Visit(object value, Type type, string path, List<UnknownRequestField> unknown) {
        if ((Nullable.GetUnderlyingType(type) ?? type) == typeof(bool) && value != null && !BooleanValue.Matches(value))
            throw new ArgumentException($"Invalid value for '{path}'.");

        switch (value) {
            case IDictionary<string, object> members when type != typeof(object) && !typeof(IDictionary).IsAssignableFrom(type):
                IModel model = Model.GetModel(type);
                AcceptedReadFields accepted = type.GetCustomAttribute<AcceptedReadFields>();
                foreach ((string name, object member) in members) {
                    IPropertyInfo property = model.GetProperty(name);
                    if (property == null || property.Attributes.OfType<IgnoreDataMemberAttribute>().Any()) {
                        if (accepted?.Accepts(name) != true)
                            unknown.Add(Unknown(path, type, name));
                    }
                    else if (property.HasSetter) {
                        Visit(member, property.PropertyType, Join(path, name), unknown);
                    }
                }

                break;
            case object[] elements when type.IsArray:
                for (int i = 0; i < elements.Length; ++i)
                    Visit(elements[i], type.GetElementType(), $"{path}[{i}]", unknown);
                break;
        }
    }
}
