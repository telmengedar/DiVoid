using Backend.Models.GoogleCloudAlerts;
using Backend.Services.GoogleCloudAlerts;
using Moq;
using Pooshit.Json;
using Pooshit.Ocelot.Entities;

namespace Backend.tests.Tests;

/// <summary>The form of the recipient value, checked without a database.</summary>
[TestFixture, Parallelizable]
public sealed class GoogleCloudAlertRecipientSettingTests {
    static GoogleCloudAlertRecipientSetting Setting() => new(new Mock<IEntityManager>(MockBehavior.Strict).Object);

    static string Stored(int tagLength) => "{\"userId\":1,\"tag\":\"" + new string('t', tagLength) + "\"}";

    [TestCase("{\"userId\":1}", "tag"), Parallelizable, Category("Unit")]
    [TestCase("{\"tag\":\"ops\"}", "userId")]
    [TestCase("{\"userId\":0,\"tag\":\"ops\"}", "userId")]
    [TestCase("{\"userId\":\"1\",\"tag\":\"ops\"}", "userId")]
    [TestCase("{\"userId\":1,\"tag\":\"two words\"}", "tag")]
    [TestCase("{\"userId\":1,\"tag\":\"a,b\"}", "tag")]
    [TestCase("{\"userId\":1,\"tag\":\"ops\",\"extra\":1}", "extra")]
    [TestCase("{\"userId\":1,\"tag\":\"te\\u200bams\"}", "format")]
    [TestCase("{\"userId\":1,\"tag\":\"\\ufeffteams\"}", "format")]
    [TestCase("{\"userId\":1,\"tag\":\"teams\\udb40\\udc01\"}", "format")]
    [TestCase("\"ops\"", "object")]
    public void Format_UnusableValue_IsRefused(string value, string reason) {
        ArgumentException? refused = Assert.ThrowsAsync<ArgumentException>(() => Setting().Format(Json.Read(value)));

        Assert.That(refused!.Message, Does.Contain(reason));
    }

    [TestCase(10, ""), Parallelizable, Category("Unit")]
    [TestCase(11, " and 1 more")]
    [TestCase(12, " and 2 more")]
    public void Format_ManyOverlongUnknownFields_NamesTenAndCutsThem(int count, string rest) {
        string[] names = Enumerable.Range(10, count).Select(number => number + new string('n', 100_000)).ToArray();
        Dictionary<string, object> value = names.ToDictionary(name => name, _ => (object)1L);

        ArgumentException? refused = Assert.ThrowsAsync<ArgumentException>(() => Setting().Format(value));

        string named = string.Join(", ", names.Take(10).Select(name => name[..64] + "..."));
        Assert.That(refused!.Message, Is.EqualTo($"Unknown fields in the value: {named}{rest}."));
    }

    [Test, Parallelizable, Category("Unit")]
    public void Format_UnknownFieldAtTheLengthLimit_NamesItWhole() {
        string name = new('n', 64);
        Dictionary<string, object> value = new() { [name] = 1L };

        ArgumentException? refused = Assert.ThrowsAsync<ArgumentException>(() => Setting().Format(value));

        Assert.That(refused!.Message, Is.EqualTo($"Unknown fields in the value: {name}."));
    }

    [Test, Parallelizable, Category("Unit")]
    public void Format_UnknownFieldInTwoCasings_DoesNotEchoItWhole() {
        string name = new('n', 100_000);
        Dictionary<string, object> value = new() { [name] = 1L, [name.ToUpperInvariant()] = 1L };

        ArgumentException? refused = Assert.ThrowsAsync<ArgumentException>(() => Setting().Format(value));

        Assert.That(refused!.Message, Has.Length.LessThan(200));
    }

    [Test, Parallelizable, Category("Unit")]
    public void Format_TagBeyondTheLimit_IsRefused() {
        Assert.ThrowsAsync<ArgumentException>(() => Setting().Format(Json.Read(Stored(129))));
    }

    [Test, Parallelizable, Category("Unit")]
    public void Read_TagAtTheLimit_GivesTheRecipient() {
        GoogleCloudAlertRecipient recipient = (GoogleCloudAlertRecipient)Setting().Read(Stored(128));

        Assert.That((recipient.UserId, recipient.Tag), Is.EqualTo((1L, new string('t', 128))));
    }

    [TestCase("garbage"), Parallelizable, Category("Unit")]
    [TestCase("{\"userId\":1}")]
    [TestCase("")]
    public void Read_UnreadableValue_Throws(string stored) {
        Assert.Throws<InvalidDataException>(() => Setting().Read(stored));
    }
}
