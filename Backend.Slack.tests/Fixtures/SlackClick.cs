namespace Backend.tests.Fixtures;

/// <summary>Builds the interaction Slack posts when somebody uses an element of a message with a small form.</summary>
public static class SlackClick {
    /// <summary>The timestamp of the clicked message.</summary>
    public const string MessageTs = "1700000200.000001";

    /// <summary>The single-use identifier of the click.</summary>
    public const string Trigger = "synthetic-trigger";

    /// <summary>Builds a click on the submit button of the form.</summary>
    /// <param name="user">The clicking user.</param>
    /// <param name="team">The workspace the click names for the user, absent when <c>null</c>.</param>
    /// <param name="channel">The conversation of the message.</param>
    /// <param name="reason">The value of the text field.</param>
    /// <param name="actionTs">The time of the click, absent when <c>null</c>.</param>
    /// <returns>The interaction fields.</returns>
    public static Dictionary<string, object> Submit(string user = SlackFixture.Member, string? team = SlackFixture.OwnTeam,
        string channel = SlackFixture.Channel, string reason = "because", string? actionTs = "1700000300.000001") {
        Dictionary<string, object> clicker = new() { ["id"] = user };
        if (team != null)
            clicker["team_id"] = team;
        return new Dictionary<string, object> {
            ["type"] = "block_actions", ["api_app_id"] = SlackFixture.App, ["token"] = "synthetic-verification-token",
            ["trigger_id"] = Trigger, ["response_url"] = "https://hooks.invalid/synthetic-response",
            ["team"] = Named(SlackFixture.OwnTeam), ["user"] = clicker, ["channel"] = Named(channel),
            ["container"] = new Dictionary<string, object> { ["type"] = "message", ["message_ts"] = MessageTs, ["channel_id"] = channel },
            ["message"] = new Dictionary<string, object> { ["ts"] = MessageTs, ["blocks"] = Blocks() },
            ["state"] = new Dictionary<string, object> {
                ["values"] = new Dictionary<string, object> {
                    ["reasons"] = new Dictionary<string, object> {
                        ["reason"] = new Dictionary<string, object> { ["type"] = "plain_text_input", ["value"] = reason }
                    }
                }
            },
            ["actions"] = new object[] { Action("button", "form", "approve", actionTs) }
        };
    }

    /// <summary>Builds one used element.</summary>
    /// <param name="type">The element type.</param>
    /// <param name="block">The block of the element.</param>
    /// <param name="action">The element identifier.</param>
    /// <param name="actionTs">The time of the use, absent when <c>null</c>.</param>
    /// <returns>The action fields.</returns>
    public static Dictionary<string, object> Action(string type, string block, string action, string? actionTs = "1700000300.000001") {
        Dictionary<string, object> fields = new() { ["type"] = type, ["block_id"] = block, ["action_id"] = action, ["value"] = "yes" };
        if (actionTs != null)
            fields["action_ts"] = actionTs;
        return fields;
    }

    static Dictionary<string, object> Named(string id) => new() { ["id"] = id };

    static object[] Blocks() => [
        Block("form",
            Element("button", "approve"), Element("button", "docs", "https://docs.invalid/"), Element("static_select", "pick"),
            Element("checkboxes", "choose")),
        new Dictionary<string, object> {
            ["type"] = "section", ["block_id"] = "aside", ["accessory"] = Element("button", "guide", "https://docs.invalid/guide")
        },
        Block("elsewhere", Element("button", "approve", "https://docs.invalid/other"))
    ];

    static Dictionary<string, object> Block(string id, params object[] elements) =>
        new() { ["type"] = "actions", ["block_id"] = id, ["elements"] = elements };

    static Dictionary<string, object> Element(string type, string action, string? url = null) {
        Dictionary<string, object> element = new() { ["type"] = type, ["action_id"] = action };
        if (url != null)
            element["url"] = url;
        return element;
    }
}
