using System.Net.Http.Headers;
using Backend.Services.Teams;

namespace Backend.tests.Tests;

/// <summary>Provider failure headers yield only fixed bounded classifications.</summary>
[TestFixture]
public sealed class TeamsFileFailureHeadersTests {
    [TestCase(null, "absent"), TestCase("Basic realm=\"private-marker\"", "unknown")]
    [TestCase("Bearer", "bearer-other"), TestCase("Bearer error=unrecognized", "bearer-other")]
    [TestCase("Bearer error=invalid_token", "invalid-token"), TestCase("bearer ERROR=\"invalid_request\"", "invalid-request")]
    [TestCase("Bearer error=insufficient_scope", "insufficient-scope")]
    [TestCase("Bearer error=invalid_token,error=invalid_request", "unknown")]
    [TestCase("Bearer error=\"invalid_token", "unknown"), TestCase("Bearer error=", "unknown")]
    [TestCase("Bearer error=invalid_token,", "unknown"), TestCase("Bearer error=invalid_token, realm", "unknown")]
    [TestCase("Bearer realm=\"private,escaped\\\"marker\",error=\"invalid_token\"", "invalid-token")]
    [TestCase("Bearer error=\"invalid\\_token\"", "invalid-token")]
    [TestCase("Bearer error=invalid_token, Bearer error=invalid_token", "unknown")]
    public void ChallengeHasFixedSemantics(string? value, string expected) {
        using HttpResponseMessage response = new();
        if (value != null) Assert.That(response.Headers.TryAddWithoutValidation("WWW-Authenticate", value), Is.True);
        Assert.That(TeamsFileFailureHeaders.Challenge(response.Headers), Is.EqualTo(expected));
    }

    [TestCase(8, 4096, "bearer-other"), TestCase(9, 4096, "unknown"), TestCase(8, 4097, "unknown")]
    public void ChallengeBoundsApplyToWholeCollection(int count, int length, string expected) {
        using HttpResponseMessage response = new();
        string[] values = Enumerable.Repeat("Basic", count - 1).Append("Bearer realm=\"" + new string('x', length - (count - 1) * 5 - 15) + "\"").ToArray();
        Assert.That(values.Sum(value => value.Length), Is.EqualTo(length));
        Assert.That(response.Headers.TryAddWithoutValidation("WWW-Authenticate", values), Is.True);
        Assert.That(TeamsFileFailureHeaders.Challenge(response.Headers), Is.EqualTo(expected));
    }

    [Test]
    public void MultipleBearerChallengesAreUnknown() {
        using HttpResponseMessage response = new();
        response.Headers.TryAddWithoutValidation("WWW-Authenticate", new[] { "Bearer error=invalid_token", "Bearer error=invalid_token" });
        Assert.That(response.Headers.NonValidated["WWW-Authenticate"].Count(), Is.EqualTo(2));
        Assert.That(TeamsFileFailureHeaders.Challenge(response.Headers), Is.EqualTo("unknown"));
    }

    [TestCase(null, false), TestCase("11111111-2222-3333-4444-555555555555", true)]
    [TestCase("11111111222233334444555555555555", true), TestCase("{11111111-2222-3333-4444-555555555555}", false)]
    [TestCase("00000000-0000-0000-0000-000000000000", false), TestCase("private-marker", false)]
    [TestCase("11111111-2222-3333-4444-555555555555x", false), TestCase("１１１１１１１１-2222-3333-4444-555555555555", false)]
    [TestCase(" 11111111222233334444555555555555 ", false)]
    [TestCase("  11111111222233334444555555555555  ", false)]
    [TestCase("\t11111111222233334444555555555555\t", false)]
    [TestCase(" 11111111-2222-3333-4444-555555555555 ", false)]
    public void CorrelationAcceptsOnlyExactNonemptyGuid(string? value, bool valid) {
        using HttpResponseMessage response = new();
        if (value != null) response.Headers.TryAddWithoutValidation("SPRequestGuid", value);
        Assert.That(TeamsFileFailureHeaders.Correlation(response.Headers, "SPRequestGuid"), Is.EqualTo(valid ? "11111111-2222-3333-4444-555555555555" : null));
    }

    [Test]
    public void MultipleCorrelationValuesAreNotCombined() {
        using HttpResponseMessage response = new();
        response.Headers.TryAddWithoutValidation("request-id", new[] { "11111111-2222-3333-4444-555555555555", "11111111-2222-3333-4444-555555555555" });
        Assert.That(response.Headers.NonValidated["request-id"].Count(), Is.EqualTo(2));
        Assert.That(TeamsFileFailureHeaders.Correlation(response.Headers, "request-id"), Is.Null);
    }
}
