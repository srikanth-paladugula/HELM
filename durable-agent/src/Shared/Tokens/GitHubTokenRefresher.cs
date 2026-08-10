using System.Globalization;
using DurableAgent.Contracts;
using DurableAgent.Shared.Secrets;

namespace DurableAgent.Shared.Tokens;

/// <summary>
/// Implements <see cref="IGitHubTokenRefresher"/> (spec §7.3): refreshes the per-user token at the
/// GitHub endpoint and persists the new secrets. A hard <c>invalid_grant</c> surfaces as a re-link.
/// Lives in <c>Shared</c> so the Worker's turn/refresh path (§10.1/§10.5) can use it directly.
/// </summary>
public sealed class GitHubTokenRefresher : IGitHubTokenRefresher
{
    private readonly IGitHubTokenEndpoint _endpoint;
    private readonly ISecretProvider _reader;
    private readonly ISecretWriter _writer;
    private readonly TimeProvider _time;

    /// <summary>Initializes the refresher.</summary>
    /// <param name="endpoint">The GitHub token endpoint.</param>
    /// <param name="reader">The secret provider (reads the refresh token).</param>
    /// <param name="writer">The secret writer (persists new tokens).</param>
    /// <param name="time">The time provider.</param>
    public GitHubTokenRefresher(IGitHubTokenEndpoint endpoint, ISecretProvider reader, ISecretWriter writer, TimeProvider time)
    {
        _endpoint = endpoint;
        _reader = reader;
        _writer = writer;
        _time = time;
    }

    /// <inheritdoc />
    public async Task<string> RefreshAsync(string oid, CancellationToken ct)
    {
        var refresh = await _reader.GetAsync(SecretNames.GhRefresh(oid), ct).ConfigureAwait(false)
            ?? throw new ReLinkRequiredException(oid);

        var token = await _endpoint.RefreshAsync(refresh, ct).ConfigureAwait(false);
        if (string.Equals(token.Error, "invalid_grant", StringComparison.Ordinal) || string.IsNullOrEmpty(token.AccessToken))
        {
            throw new ReLinkRequiredException(oid, "GitHub refresh failed.", null);
        }

        var expiry = _time.GetUtcNow().AddSeconds(token.ExpiresIn > 0 ? token.ExpiresIn : 3600);
        await _writer.SetAsync(SecretNames.GhToken(oid), token.AccessToken!, ct).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(token.RefreshToken))
        {
            await _writer.SetAsync(SecretNames.GhRefresh(oid), token.RefreshToken, ct).ConfigureAwait(false);
        }

        await _writer.SetAsync(SecretNames.GhExp(oid), expiry.ToString("O", CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
        return token.AccessToken!;
    }
}
