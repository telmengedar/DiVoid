using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Backend.Services.Slack;

/// <summary>Verifies the signature Slack puts on its requests.</summary>
public static class SlackRequestSignature {
    const long ToleranceSeconds = 5 * 60;

    /// <summary>Checks the request time and the HMAC over the raw body.</summary>
    /// <param name="secret">The app signing secret.</param>
    /// <param name="timestamp">The request timestamp header in Unix seconds.</param>
    /// <param name="signature">The request signature header.</param>
    /// <param name="body">The unparsed request body.</param>
    /// <param name="now">The current Unix time in seconds.</param>
    /// <returns>Whether Slack sent exactly this body within the last five minutes.</returns>
    public static bool IsValid(string secret, string timestamp, string signature, byte[] body, long now) {
        if (!long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out long sent) ||
            Math.Abs(now - sent) > ToleranceSeconds || signature == null)
            return false;
        byte[] message = [.. Encoding.UTF8.GetBytes("v0:" + timestamp + ":"), .. body];
        string expected = "v0=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), message));
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(signature));
    }
}
