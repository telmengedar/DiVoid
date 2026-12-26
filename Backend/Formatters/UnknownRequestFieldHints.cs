using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using Backend.Models.Messages;
using Backend.Models.Nodes;
using Pooshit.Json.Models;
using Model = Pooshit.Json.Models.Model;

namespace Backend.Formatters;

/// <summary>
/// sentences telling where the value of a usual mix-up belongs
/// </summary>
public static class UnknownRequestFieldHints {
    const string Links = "Use 'links' with a list of node ids, or POST /api/nodes/{id}/links.";
    const string Recipient = "Use 'recipientId'.";

    static readonly Dictionary<(Type, string), string> Hints = new() {
        [(typeof(NodeDetails), "extra_links")] = Links,
        [(typeof(NodeDetails), "linkedto")] = Links,
        [(typeof(NodeDetails), "project_id")] = "Use 'rootNodeId' for the project and 'links' for its group.",
        [(typeof(MessageDetails), "recipientuserid")] = Recipient,
        [(typeof(MessageDetails), "recipient_user_id")] = Recipient
    };

    /// <summary>
    /// hint for an unknown field
    /// </summary>
    /// <param name="field">field which was refused</param>
    /// <returns>one sentence, or null if there is nothing to suggest</returns>
    public static string For(UnknownRequestField field) {
        if (Hints.TryGetValue((field.Target, field.Name.ToLowerInvariant()), out string hint))
            return hint;

        string sent = WithoutSeparators(field.Name);
        string known = Model.GetModel(field.Target).Properties
                            .Where(p => !p.Attributes.OfType<IgnoreDataMemberAttribute>().Any())
                            .Select(p => p.Name)
                            .FirstOrDefault(n => string.Equals(WithoutSeparators(n), sent, StringComparison.OrdinalIgnoreCase));
        return known == null ? null : $"Use '{char.ToLowerInvariant(known[0])}{known[1..]}' instead of '{field.Name}'.";
    }

    static string WithoutSeparators(string name) => name.Replace("_", "").Replace("-", "");
}
