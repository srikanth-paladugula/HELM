using System.Text;
using System.Text.Json;
using DurableAgent.Contracts;
using DurableAgent.Shared.Secrets;
using DurableAgent.Shared.Security;

namespace DurableAgent.Linking;

/// <summary>The signed OAuth <c>state</c> payload (spec §7.1).</summary>
/// <param name="Oid">The Entra object id starting the link.</param>
/// <param name="Nonce">A random nonce.</param>
/// <param name="Exp">Expiry (unix seconds); the flow must complete within ~10 minutes.</param>
public sealed record StatePayload(string Oid, string Nonce, long Exp);

/// <summary>
/// Signs and verifies the OAuth <c>state</c> value (spec §7.1) with an HMAC key from Key Vault. The
/// state binds the flow to an <c>oid</c> and a short expiry, and is verified on callback (§7.2).
/// </summary>
public sealed class StateSigner
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private readonly ISecretProvider _secrets;
    private readonly TimeProvider _time;

    /// <summary>Initializes the signer.</summary>
    /// <param name="secrets">The secret provider (supplies the HMAC key).</param>
    /// <param name="time">The time provider.</param>
    public StateSigner(ISecretProvider secrets, TimeProvider time)
    {
        _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <summary>Signs a fresh state for a user.</summary>
    /// <param name="oid">The Entra object id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The signed state value.</returns>
    public async Task<string> SignAsync(string oid, CancellationToken ct)
    {
        var key = await KeyAsync(ct).ConfigureAwait(false);
        var payload = new StatePayload(oid, Guid.NewGuid().ToString("N"), (_time.GetUtcNow() + Lifetime).ToUnixTimeSeconds());
        return HmacToken.Encode(JsonSerializer.Serialize(payload, Json), key);
    }

    /// <summary>Verifies a state value and returns its payload, or <see langword="null"/> if invalid/expired.</summary>
    /// <param name="state">The state value.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The payload when valid; otherwise <see langword="null"/>.</returns>
    public async Task<StatePayload?> VerifyAsync(string state, CancellationToken ct)
    {
        var key = await KeyAsync(ct).ConfigureAwait(false);
        if (!HmacToken.TryDecode(state, key, out var json))
        {
            return null;
        }

        StatePayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<StatePayload>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }

        if (payload is null || DateTimeOffset.FromUnixTimeSeconds(payload.Exp) < _time.GetUtcNow())
        {
            return null;
        }

        return payload;
    }

    private async Task<byte[]> KeyAsync(CancellationToken ct) =>
        Encoding.UTF8.GetBytes(await _secrets.GetRequiredAsync(SecretNames.HmacSigningKey, ct).ConfigureAwait(false));
}
