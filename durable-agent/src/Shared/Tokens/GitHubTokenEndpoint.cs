using System.Net.Http.Json;
using System.Text.Json.Serialization;
using DurableAgent.Contracts;
using DurableAgent.Shared.Secrets;
using Microsoft.Extensions.Configuration;

namespace DurableAgent.Shared.Tokens;

/// <summary>A GitHub OAuth token endpoint response (spec §7.2).</summary>
/// <param name="AccessToken">The access token.</param>
/// <param name="RefreshToken">The refresh token, if issued.</param>
/// <param name="ExpiresIn">Access-token lifetime in seconds.</param>
/// <param name="Error">A GitHub error code (e.g. <c>invalid_grant</c>), if any.</param>
public sealed record GitHubTokenResponse(string? AccessToken, string? RefreshToken, int ExpiresIn, string? Error);

/// <summary>
/// Talks to the GitHub OAuth token endpoint (spec §7.2/§7.3). Lives in <c>Shared</c> because both the
/// linking web-flow (Api) and the token refresh (Worker) use it. Abstracted for testability.
/// </summary>
public interface IGitHubTokenEndpoint
{
    /// <summary>Exchanges an authorization code + PKCE verifier for tokens.</summary>
    /// <param name="code">The authorization code.</param>
    /// <param name="codeVerifier">The PKCE code verifier.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The token response.</returns>
    public Task<GitHubTokenResponse> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken ct);

    /// <summary>Refreshes an access token using a refresh token.</summary>
    /// <param name="refreshToken">The refresh token.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The token response.</returns>
    public Task<GitHubTokenResponse> RefreshAsync(string refreshToken, CancellationToken ct);
}

/// <summary>
/// <see cref="IGitHubTokenEndpoint"/> over a typed, resilient <see cref="HttpClient"/> (spec §14.4).
/// The client id is non-secret config; the client secret is read from Key Vault (§7.2).
/// </summary>
public sealed class HttpGitHubTokenEndpoint : IGitHubTokenEndpoint
{
    private const string TokenUrl = "https://github.com/login/oauth/access_token";

    private readonly HttpClient _http;
    private readonly IConfiguration _config;
    private readonly ISecretProvider _secrets;

    /// <summary>Initializes the endpoint client.</summary>
    /// <param name="http">The typed HTTP client.</param>
    /// <param name="config">Configuration (client id, redirect uri).</param>
    /// <param name="secrets">The secret provider (client secret).</param>
    public HttpGitHubTokenEndpoint(HttpClient http, IConfiguration config, ISecretProvider secrets)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
    }

    /// <inheritdoc />
    public async Task<GitHubTokenResponse> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken ct)
    {
        var secret = await _secrets.GetRequiredAsync(SecretNames.GitHubClientSecret, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["client_id"] = _config[ConfigKeys.GitHubClientId] ?? "",
            ["client_secret"] = secret,
            ["code"] = code,
            ["code_verifier"] = codeVerifier,
            ["redirect_uri"] = _config[ConfigKeys.GitHubRedirectUri] ?? "",
            ["grant_type"] = "authorization_code",
        };
        return await PostAsync(form, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<GitHubTokenResponse> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        var secret = await _secrets.GetRequiredAsync(SecretNames.GitHubClientSecret, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["client_id"] = _config[ConfigKeys.GitHubClientId] ?? "",
            ["client_secret"] = secret,
            ["refresh_token"] = refreshToken,
            ["grant_type"] = "refresh_token",
        };
        return await PostAsync(form, ct).ConfigureAwait(false);
    }

    private async Task<GitHubTokenResponse> PostAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        using var content = new FormUrlEncodedContent(form);
        using var request = new HttpRequestMessage(HttpMethod.Post, TokenUrl) { Content = content };
        request.Headers.Accept.ParseAdd("application/json");

        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<TokenBody>(ct).ConfigureAwait(false);
        return new GitHubTokenResponse(body?.AccessToken, body?.RefreshToken, body?.ExpiresIn ?? 0, body?.Error);
    }

    private sealed record TokenBody(
        [property: JsonPropertyName("access_token")] string? AccessToken,
        [property: JsonPropertyName("refresh_token")] string? RefreshToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn,
        [property: JsonPropertyName("error")] string? Error);
}
