using System.Security.Cryptography;
using System.Text;

namespace FlowPilot.Api.Workflows;

public static class WebhookSignature
{
    public static string Create(string key, string timestamp, string eventId, string body) =>
        "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(timestamp + "." + eventId + "." + body))).ToLowerInvariant();

    public static bool Verify(string key, string timestamp, string eventId, string body, string signature, DateTimeOffset now)
    {
        if (!long.TryParse(timestamp, out var seconds) || Math.Abs(now.ToUnixTimeSeconds() - seconds) > 300 || eventId.Length is < 8 or > 128 || !signature.StartsWith("sha256=", StringComparison.Ordinal)) return false;
        var expected = Encoding.UTF8.GetBytes(Create(key, timestamp, eventId, body));
        var supplied = Encoding.UTF8.GetBytes(signature.ToLowerInvariant());
        return expected.Length == supplied.Length && CryptographicOperations.FixedTimeEquals(expected, supplied);
    }
}
