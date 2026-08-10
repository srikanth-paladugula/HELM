using System.Globalization;
using DurableAgent.Contracts;
using DurableAgent.Shared.Secrets;
using DurableAgent.Shared.Tokens;
using Microsoft.Extensions.Configuration;

namespace DurableAgent.Linking;

/// <summary>The result of starting a GitHub link (spec §7.1).</summary>
/// <param name="AuthorizeUrl">The GitHub authorize URL to redirect the user to.</param>
/// <param name="State">The signed state value.</param>
public sealed record LinkStart(string AuthorizeUrl, string State);

/// <summary>
/// Implements the GitHub OAuth web-flow (spec §7.1/§7.2): builds the PKCE authorize URL with a signed
/// state, and on callback exchanges the code and persists the per-user tokens to Key Vault. Raw
/// tokens never leave this service except into Key Vault (§16).
/// </summary>
public sealed class GitHubOAuthService
{
    private const string AuthorizeUrl = "https://github.com/login/oauth/authorize";

    private readonly StateSigner _state;
    private readonly IPkceStore _pkce;
    private readonly IGitHubTokenEndpoint _endpoint;
    private readonly ISecretWriter _secrets;
    private readonly IConfiguration _config;
    private readonly TimeProvider _time;

    /// <summary>Initializes the service.</summary>
    /// <param name="state">The state signer.</param>
    /// <param name="pkce">The PKCE store.</param>
    /// <param name="endpoint">The GitHub token endpoint.</param>
    /// <param name="secrets">The secret writer.</param>
    /// <param name="config">Configuration (client id, redirect uri, scopes).</param>
    /// <param name="time">The time provider.</param>
    public GitHubOAuthService(
        StateSigner state, IPkceStore pkce, IGitHubTokenEndpoint endpoint,
        ISecretWriter secrets, IConfiguration config, TimeProvider time)
    {
        _state = state;
        _pkce = pkce;
        _endpoint = endpoint;
        _secrets = secrets;
        _config = config;
        _time = time;
    }

    /// <summary>Begins the link flow for a user (spec §7.1).</summary>
    /// <param name="oid">The Entra object id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The authorize URL and signed state.</returns>
    public async Task<LinkStart> StartAsync(string oid, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(oid);
        var pkce = PkceGenerator.Create();
        var state = await _state.SignAsync(oid, ct).ConfigureAwait(false);
        await _pkce.SaveAsync(state, pkce.Verifier, ct).ConfigureAwait(false);

        var query = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["client_id"] = _config[ConfigKeys.GitHubClientId],
            ["redirect_uri"] = _config[ConfigKeys.GitHubRedirectUri],
            ["scope"] = _config[ConfigKeys.GitHubScopes],
            ["state"] = state,
            ["code_challenge"] = pkce.Challenge,
            ["code_challenge_method"] = "S256",
        };
        var url = Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(AuthorizeUrl, query);
        return new LinkStart(url, state);
    }

    /// <summary>Completes the link flow on callback (spec §7.2). Returns the linked user's oid.</summary>
    /// <param name="code">The authorization code.</param>
    /// <param name="state">The signed state value.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The linked user's object id.</returns>
    public async Task<string> CompleteAsync(string code, string state, CancellationToken ct)
    {
        var payload = await _state.VerifyAsync(state, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Invalid or expired OAuth state.");
        var verifier = await _pkce.TakeAsync(state, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Missing PKCE verifier for state.");

        var token = await _endpoint.ExchangeCodeAsync(code, verifier, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(token.AccessToken))
        {
            throw new InvalidOperationException($"GitHub token exchange failed: {token.Error ?? "unknown"}.");
        }

        await PersistAsync(payload.Oid, token, ct).ConfigureAwait(false);
        return payload.Oid;
    }

    private async Task PersistAsync(string oid, GitHubTokenResponse token, CancellationToken ct)
    {
        var expiry = _time.GetUtcNow().AddSeconds(token.ExpiresIn > 0 ? token.ExpiresIn : 3600);
        await _secrets.SetAsync(SecretNames.GhToken(oid), token.AccessToken!, ct).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(token.RefreshToken))
        {
            await _secrets.SetAsync(SecretNames.GhRefresh(oid), token.RefreshToken, ct).ConfigureAwait(false);
        }

        await _secrets.SetAsync(SecretNames.GhExp(oid), expiry.ToString("O", CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
    }
}
