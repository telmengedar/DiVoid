using Backend.Extensions;
using Backend.Models.GoogleCloudAlerts;
using Backend.Models.Users;
using Backend.Services.Settings;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Fields;
using Pooshit.Ocelot.Tokens;

namespace Backend.Services.GoogleCloudAlerts;

/// <summary>The setting naming who receives the alerts; unset means no alerts are accepted.</summary>
public sealed class GoogleCloudAlertRecipientSetting(IEntityManager database) : Setting<GoogleCloudAlertRecipient> {
    const string UserIdField = "userId";
    const string TagField = "tag";
    const int MaximumTagLength = 128;
    const int NamedFields = 10;
    const int NameLength = 64;

    /// <inheritdoc />
    public override string Name => "google-cloud-alerts.recipient";

    /// <inheritdoc />
    public override string Description => "Who receives the alerts of Google Cloud Monitoring: the user (userId) and the tag the message subject starts with.";

    /// <inheritdoc />
    protected override GoogleCloudAlertRecipient Parse(object value) {
        if (value is not IDictionary<string, object> given)
            throw new ArgumentException($"The value must be an object with {UserIdField} and {TagField}.");

        string[] unknown = given.Keys.Except([UserIdField, TagField], StringComparer.OrdinalIgnoreCase).ToArray();
        if (unknown.Length > 0) {
            string named = string.Join(", ", unknown.Take(NamedFields)
                                                    .Select(name => name.Length > NameLength ? name.Truncate(NameLength) + "..." : name));
            string rest = unknown.Length > NamedFields ? $" and {unknown.Length - NamedFields} more" : "";
            throw new ArgumentException($"Unknown fields in the value: {named}{rest}.");
        }

        Dictionary<string, object> fields = new(given, StringComparer.OrdinalIgnoreCase);

        if (!fields.TryGetValue(UserIdField, out object id) || id is not long userId || userId <= 0)
            throw new ArgumentException($"{UserIdField} must be the id of the user who receives the alerts.");

        if (!fields.TryGetValue(TagField, out object text) || text is not string tag || tag.Length == 0 || tag.Length > MaximumTagLength ||
            tag.HasBlankControlOrFormat() || tag.Any("[],".Contains))
            throw new ArgumentException(
                $"{TagField} must be a tag of at most {MaximumTagLength} characters without blanks, control or format characters, commas or brackets.");

        return new() { UserId = userId, Tag = tag };
    }

    /// <inheritdoc />
    protected override async Task Verify(GoogleCloudAlertRecipient value) {
        long userId = value.UserId;
        long users = await database.Load<User>(DB.Count())
                                   .Where(user => user.Id == userId && user.Enabled)
                                   .ExecuteScalarAsync<long>();
        if (users == 0)
            throw new ArgumentException($"There is no enabled user with id {userId}.");
    }
}
