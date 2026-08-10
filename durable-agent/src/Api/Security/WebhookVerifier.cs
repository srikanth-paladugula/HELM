using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DurableAgent.Contracts;
using DurableAgent.Shared.Secrets;
using Microsoft.Extensions.Configuration;

namespace DurableAgent.Api.Security;

/// <summary>
/// Verifies inbound webhook authenticity (spec §6.5): an HMAC-SHA256 signature over
/// <c>{timestamp}.{body}</c> using the per-source signing secret (<c>webhook-sign-{source}</c>), plus a
/// timestamp replay window (<c>Webhook:SignatureToleranceSeconds</c>). No Entra auth is involved.
/// </summary>
public sealed class WebhookVerifier
{
    private readonly ISecretProvider _secrets;
    private readonly TimeProvider _time;
    private readonly int _toleranceSeconds;

    /// <summary>Initializes the verifier.</summary>
    /// <param name="secrets">The secret provider (per-source signing key).</param>
    /// <param name="config">Configuration (tolerance window).</param>
    /// <param name="time">The time provider.</param>
    public WebhookVerifier(ISecretProvider secrets, IConfiguration config, TimeProvider time)
    {
        _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        ArgumentNullException.ThrowIfNull(config);
        _toleranceSeconds = int.TryParse(config[ConfigKeys.WebhookSignatureToleranceSeconds], out var t) ? t : 300;
    }

    /// <summary>Verifies a webhook signature and timestamp window.</summary>
    /// <param name="source">The webhook source key.</param>
    /// <param name="signatureHex">The hex HMAC signature header.</param>
    /// <param name="timestamp">The unix-seconds timestamp header.</param>
    /// <param name="body">The raw request body.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns><see langword="true"/> when the signature is valid and within the window.</returns>
    public async Task<bool> VerifyAsync(string source, string? signatureHex, string? timestamp, byte[] body, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(signatureHex) || string.IsNullOrEmpty(timestamp) ||
            !long.TryParse(timestamp, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ts))
        {
            return false;
        }

        var skew = Math.Abs(_time.GetUtcNow().ToUnixTimeSeconds() - ts);
        if (skew > _toleranceSeconds)
        {
            return false;
        }

        var secret = await _secrets.GetAsync(SecretNames.WebhookSign(source), ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(secret))
        {
            return false;
        }

        var signed = new byte[Encoding.UTF8.GetByteCount(timestamp) + 1 + body.Length];
        var n = Encoding.UTF8.GetBytes(timestamp, signed);
        signed[n] = (byte)'.';
        body.CopyTo(signed, n + 1);

        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), signed);
        byte[] provided;
        try
        {
            provided = Convert.FromHexString(signatureHex);
        }
        catch (FormatException)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(provided, expected);
    }
}
