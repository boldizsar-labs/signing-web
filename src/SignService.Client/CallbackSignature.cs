using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SignService.Client;

/// <summary>
/// Checks the Sign-Signature header of a callback: t=&lt;unix seconds&gt;,v1=&lt;hex HMAC-SHA256(secret,
/// t + "." + body)&gt;, with a second v1 while the service's secret is being replaced. Use the raw request body,
/// before any JSON parsing.
/// </summary>
public static class CallbackSignature
{
    public const string SignatureHeader = "Sign-Signature";
    public const string EventIdHeader = "Sign-Event-Id";

    /// <summary>True if any v1 matches the secret and t is within tolerance (default 5 minutes) of now.</summary>
    public static bool Verify(string? header, ReadOnlySpan<byte> body, string secret, TimeSpan? tolerance = null,
        DateTimeOffset? now = null)
    {
        if (string.IsNullOrEmpty(header))
        {
            return false;
        }
        long? t = null;
        var candidates = new List<string>();
        foreach (string part in header.Split(','))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }
            string key = part[..eq].Trim();
            string value = part[(eq + 1)..].Trim();
            if (key == "t" && long.TryParse(value, out long parsed))
            {
                t = parsed;
            }
            else if (key == "v1")
            {
                candidates.Add(value);
            }
        }
        if (t is null || candidates.Count == 0)
        {
            return false;
        }
        long current = (now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        if (Math.Abs(current - t.Value) > (tolerance ?? TimeSpan.FromMinutes(5)).TotalSeconds)
        {
            return false;
        }
        byte[] prefix = Encoding.ASCII.GetBytes(t.Value + ".");
        byte[] signed = new byte[prefix.Length + body.Length];
        prefix.CopyTo(signed, 0);
        body.CopyTo(signed.AsSpan(prefix.Length));
        byte[] expected = Encoding.ASCII.GetBytes(
            Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), signed)));
        return candidates.Any(c => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(c), expected));
    }

    /// <summary>The event in the body; call after <see cref="Verify"/>. The same EventId may come more than once.</summary>
    public static CallbackEvent Parse(ReadOnlySpan<byte> body) =>
        JsonSerializer.Deserialize<CallbackEvent>(body, SignServiceClient.Json)
        ?? throw new JsonException("Empty callback body");
}
