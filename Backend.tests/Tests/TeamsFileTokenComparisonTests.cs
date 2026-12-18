using System.Text;
using Backend.Services.Teams;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Failure-only token descriptions preserve strict payload types and uncertainty.</summary>
[TestFixture]
public sealed class TeamsFileTokenComparisonTests {
    const string Id = "11111111-2222-3333-4444-555555555555";
    const string Other = "22222222-2222-3333-4444-555555555555";
    const string Resource = "00000003-0000-0ff1-ce00-000000000000";
    static string Token(string json) => "private-header." + Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".private-signature";
    static TeamsFileTokenProfile Read(string json) => TeamsFileTokenComparison.Read(Token(json), "tenant.sharepoint.com", Id, Id);

    [TestCase(Resource, "sharepoint-app-id", true, null), TestCase("api://" + Resource, "sharepoint-app-id", true, null)]
    [TestCase(Resource + "/tenant.sharepoint.com", "sharepoint-app-id-host", true, true)]
    [TestCase("api://" + Resource + "/other.sharepoint.com", "sharepoint-app-id-host", true, false)]
    [TestCase("https://tenant.sharepoint.com/", "https-url", true, true), TestCase("https://other.sharepoint.com", "https-url", true, false)]
    [TestCase("https://graph.microsoft.com", "https-url", false, false), TestCase("00000003-0000-0000-c000-000000000000", "other", false, null)]
    [TestCase(Resource + "/tenant.sharepoint.com/path", "other", false, null), TestCase("https://tenant.sharepoint.com/?private=marker", "other", false, null)]
    public void AudienceFamilyDoesNotImplyHostEquality(string audience, string kind, bool resource, bool? host) {
        TeamsFileTokenProfile profile = Read(Json.WriteString(new Dictionary<string, object> { ["aud"] = audience }));
        Assert.That(profile.TokenProfile, Is.EqualTo("readable"));
        Assert.That((profile.AudienceKind, profile.AudienceResourceMatches, profile.AudienceHostMatches), Is.EqualTo((kind, (bool?)resource, host)));
    }

    [TestCase("{}", null, null, false), TestCase("{\"aud\":[],\"roles\":null}", null, null, null)]
    [TestCase("{\"tid\":\"" + Id + "\",\"appid\":\"" + Id + "\",\"roles\":[]}", true, true, false)]
    [TestCase("{\"tid\":\"" + Other + "\",\"azp\":\"" + Other + "\",\"roles\":[\"secret-role\"]}", false, false, true)]
    [TestCase("{\"appid\":\"" + Id + "\",\"azp\":\"" + Id + "\"}", null, true, false)]
    [TestCase("{\"appid\":\"" + Id + "\",\"azp\":\"" + Other + "\",\"roles\":[1]}", null, null, null)]
    [TestCase("{\"tid\":17,\"appid\":null,\"azp\":\"" + Id + "\",\"roles\":[\"\"]}", null, null, null)]
    [TestCase("{\"tid\":\" 11111111-2222-3333-4444-555555555555 \"}", null, null, false)]
    [TestCase("{\"appid\":\" 11111111-2222-3333-4444-555555555555 \"}", null, null, false)]
    [TestCase("{\"azp\":\" 11111111-2222-3333-4444-555555555555 \"}", null, null, false)]
    public void ClaimsRetainTypedUnknownSemantics(string json, bool? tenant, bool? client, bool? roles) {
        TeamsFileTokenProfile profile = Read(json);
        Assert.That(profile.TokenProfile, Is.EqualTo("readable"));
        Assert.That((profile.TokenTenantMatchesSelected, profile.TokenClientMatchesBot, profile.RolesPresent), Is.EqualTo((tenant, client, roles)));
    }

    [TestCase("[]"), TestCase("{\"aud\":\"a\",\"aud\":\"b\"}"), TestCase("{\"ignored\":1,\"ignored\":2}"), TestCase("{bad"), TestCase("{\"x\":[[[[[[[[[]]]]]]]]]}")]
    [TestCase("{\"aud\":\"\\uD800\"}"), TestCase("{\"\\uD800\":1}"), TestCase("{\"roles\":[\"\\uD800\"]}")]
    [TestCase("{\"tid\":\"\\uDFFF\"}"), TestCase("{\"appid\":\"\\uD800\"}"), TestCase("{\"azp\":\"\\uD800\"}")]
    public void InvalidPayloadIsUnreadable(string json) => Assert.That(Read(json), Is.EqualTo(new TeamsFileTokenProfile()));

    [TestCase(null, "absent"), TestCase("opaque", "unreadable"), TestCase("a.!.c", "unreadable"), TestCase("a._w.c", "unreadable"), TestCase("a.e30=extra.c", "unreadable"), TestCase("a.e30.", "unreadable")]
    public void InvalidCompactTokensDoNotBecomeMismatch(string? token, string expected) => Assert.That(TeamsFileTokenComparison.Read(token!, "tenant.sharepoint.com", Id, Id), Is.EqualTo(new TeamsFileTokenProfile(expected)));

    [TestCase(32768, "readable"), TestCase(32769, "unreadable")]
    public void DecodedPayloadBoundIsExact(int size, string expected) => Assert.That(Read(Json.WriteString(new Dictionary<string, object> { ["private"] = new string('x', size - 14) })).TokenProfile, Is.EqualTo(expected));

    [Test]
    public void CompactTokenBoundIsEnforced() => Assert.That(TeamsFileTokenComparison.Read(new string('x', 65537), "tenant.sharepoint.com", Id, Id), Is.EqualTo(new TeamsFileTokenProfile()));
}
