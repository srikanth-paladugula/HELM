using System.Security.Cryptography;
using System.Buffers.Text;
using System.Text;

namespace DurableAgent.Shared.Security;

/// <summary>
/// A compact, tamper-evident token codec: <c>base64url(payload).base64url(hmacSha256(payload))</c>
/// (spec §7.1/§7.4). Used for the OAuth <c>state</c> value and the approval token. Verification is
/// constant-time.
/// </summary>
public static class HmacToken
{
    /// <summary>Encodes a payload as a signed token.</summary>
    /// <param name="payloadJson">The payload (JSON) to sign.</param>
    /// <param name="key">The HMAC key bytes.</param>
    /// <returns>The signed token.</returns>
    public static string Encode(string payloadJson, byte[] key)
    {
        ArgumentNullException.ThrowIfNull(payloadJson);
        ArgumentNullException.ThrowIfNull(key);
        var payload = Encoding.UTF8.GetBytes(payloadJson);
        var mac = HMACSHA256.HashData(key, payload);
        return $"{Base64Url.EncodeToString(payload)}.{Base64Url.EncodeToString(mac)}";
    }

    /// <summary>Verifies a token's signature and returns its payload.</summary>
    /// <param name="token">The signed token.</param>
    /// <param name="key">The HMAC key bytes.</param>
    /// <param name="payloadJson">The recovered payload (JSON) when valid.</param>
    /// <returns><see langword="true"/> when the signature is valid.</returns>
    public static bool TryDecode(string token, byte[] key, out string payloadJson)
    {
        payloadJson = "";
        ArgumentNullException.ThrowIfNull(key);
        if (string.IsNullOrEmpty(token))
        {
            return false;
        }

        var dot = token.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0 || dot != token.LastIndexOf('.'))
        {
            return false;
        }

        byte[] payload;
        byte[] mac;
        try
        {
            payload = Base64Url.DecodeFromChars(token.AsSpan(0, dot));
            mac = Base64Url.DecodeFromChars(token.AsSpan(dot + 1));
        }
        catch (FormatException)
        {
            return false;
        }

        var expected = HMACSHA256.HashData(key, payload);
        if (!CryptographicOperations.FixedTimeEquals(mac, expected))
        {
            return false;
        }

        payloadJson = Encoding.UTF8.GetString(payload);
        return true;
    }
}
