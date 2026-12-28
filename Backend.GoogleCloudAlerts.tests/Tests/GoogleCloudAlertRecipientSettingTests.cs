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
    [TestCase("{\"userId\":1,\"tag\":\"te\\u200bams\"}", "invisible")]
    [TestCase("{\"userId\":1,\"tag\":\"\\ufeffteams\"}", "invisible")]
    [TestCase("{\"userId\":1,\"tag\":\"teams\\udb40\\udc01\"}", "invisible")]
    [TestCase("\"ops\"", "object")]
    public void Format_UnusableValue_IsRefused(string value, string reason) {
        ArgumentException? refused = Assert.ThrowsAsync<ArgumentException>(() => Setting().Format(Json.Read(value)));

        Assert.That(refused!.Message, Does.Contain(reason));
    }

    [Test, Parallelizable, Category("Unit")]
    public void Format_ManyOverlongUnknownFields_NamesFewAndCutsThem() {
        Dictionary<string, object> value = Enumerable.Range(10, 12).ToDictionary(number => number + new string('n', 100_000), _ => (object)1L);

        ArgumentException? refused = Assert.ThrowsAsync<ArgumentException>(() => Setting().Format(value));

        Assert.That(refused!.Message, Does.Contain("10" + new string('n', 62) + "..., ").And.EndWith(" and 2 more."));
        Assert.That(refused.Message, Has.Length.LessThan(1000));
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
