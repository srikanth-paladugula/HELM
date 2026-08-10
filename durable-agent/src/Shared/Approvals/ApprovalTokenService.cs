using System.Text;
using System.Text.Json;
using DurableAgent.Contracts;
using DurableAgent.Shared.Secrets;
using DurableAgent.Shared.Security;

namespace DurableAgent.Shared.Approvals;

/// <summary>
/// <see cref="IApprovalTokenIssuer"/> using an HMAC-signed <c>base64url(payload).hmac</c> token
/// (spec §7.4). The HMAC key comes from Key Vault via <see cref="ISecretProvider"/>; the payload
/// carries the conversation, approval, approver, and expiry.
/// </summary>
public sealed class ApprovalTokenService : IApprovalTokenIssuer
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly ISecretProvider _secrets;
    private readonly TimeProvider _time;

    /// <summary>Initializes the service.</summary>
    /// <param name="secrets">The secret provider (supplies the HMAC key).</param>
    /// <param name="time">The time provider.</param>
    public ApprovalTokenService(ISecretProvider secrets, TimeProvider time)
    {
        _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <inheritdoc />
    public async Task<string> IssueAsync(string conversationId, ApprovalRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var key = await KeyAsync(ct).ConfigureAwait(false);
        var exp = (_time.GetUtcNow() + request.Sla).ToUnixTimeSeconds();
        var payload = new Payload(conversationId, request.ApprovalId, request.ApproverOid, exp);
        return HmacToken.Encode(JsonSerializer.Serialize(payload, Json), key);
    }

    /// <inheritdoc />
    public async Task<ApprovalTokenClaims?> VerifyAsync(string token, CancellationToken ct)
    {
        var key = await KeyAsync(ct).ConfigureAwait(false);
        if (!HmacToken.TryDecode(token, key, out var json))
        {
            return null;
        }

        Payload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<Payload>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }

        if (payload is null || DateTimeOffset.FromUnixTimeSeconds(payload.Exp) < _time.GetUtcNow())
        {
            return null;
        }

        return new ApprovalTokenClaims(payload.ConversationId, payload.ApprovalId, payload.ApproverOid);
    }

    private async Task<byte[]> KeyAsync(CancellationToken ct) =>
        Encoding.UTF8.GetBytes(await _secrets.GetRequiredAsync(SecretNames.HmacSigningKey, ct).ConfigureAwait(false));

    private sealed record Payload(string ConversationId, string ApprovalId, string ApproverOid, long Exp);
}
