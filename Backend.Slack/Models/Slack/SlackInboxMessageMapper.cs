using Pooshit.Ocelot.Fields;
using Pooshit.Ocelot.Tokens;

namespace Backend.Models.Slack;

/// <summary>Whitelists public Slack inbox message fields.</summary>
public sealed class SlackInboxMessageMapper : FieldMapper<SlackInboxMessageDetails, SlackInbound> {
    /// <summary>Creates the public projection.</summary>
    public SlackInboxMessageMapper() : base(Mappings()) { }

    static IEnumerable<FieldMapping<SlackInboxMessageDetails>> Mappings() {
        yield return new FieldMapping<SlackInboxMessageDetails, long>("messageid", row => row.MessageId, (row, value) => row.MessageId = value);
        yield return new FieldMapping<SlackInboxMessageDetails, string>("externalauthordisplayname", DB.Property<SlackInbound>(row => row.SenderName, "slackinbound"), (row, value) => row.ExternalAuthorDisplayName = value);
        yield return new FieldMapping<SlackInboxMessageDetails, string>("kind", DB.Property<SlackInbound>(row => row.Kind, "slackinbound"), (row, value) => (row.Slack ??= new()).Kind = value);
        yield return new FieldMapping<SlackInboxMessageDetails, bool>("replyable", DB.Property<SlackInbound>(row => row.Replyable, "slackinbound"), (row, value) => (row.Slack ??= new()).Replyable = value);
        yield return new FieldMapping<SlackInboxMessageDetails, string>("conversationid", DB.Property<SlackInbound>(row => row.ConversationId, "slackinbound"), (row, value) => (row.Slack ??= new()).ConversationId = value);
        yield return new FieldMapping<SlackInboxMessageDetails, string>("threadts", DB.Property<SlackInbound>(row => row.ThreadTs, "slackinbound"), (row, value) => (row.Slack ??= new()).ThreadTs = value);
        yield return new FieldMapping<SlackInboxMessageDetails, string>("senderid", DB.Property<SlackInbound>(row => row.SenderId, "slackinbound"), (row, value) => (row.Slack ??= new()).SenderId = value);
        yield return new FieldMapping<SlackInboxMessageDetails, string>("senderworkspaceid", DB.Property<SlackInbound>(row => row.SenderWorkspaceId, "slackinbound"), (row, value) => (row.Slack ??= new()).SenderWorkspaceId = value);
    }
}
