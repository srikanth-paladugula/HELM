namespace DurableAgent.Contracts;

/// <summary>
/// Key Vault secret names, including per-<c>oid</c> and per-source builders.
/// <c>ISecretProvider</c> and <c>ITokenBroker</c> reference these exclusively —
/// never a string literal at the use site.
/// </summary>
public static class SecretNames
{
    /// <summary>Per-user GitHub access token secret name.</summary>
    /// <param name="oid">Entra object id of the user.</param>
    /// <returns>The Key Vault secret name.</returns>
    public static string GhToken(string oid) => $"gh-token-{oid}";

    /// <summary>Per-user GitHub refresh token secret name.</summary>
    /// <param name="oid">Entra object id of the user.</param>
    /// <returns>The Key Vault secret name.</returns>
    public static string GhRefresh(string oid) => $"gh-refresh-{oid}";

    /// <summary>Per-user GitHub token expiry secret name.</summary>
    /// <param name="oid">Entra object id of the user.</param>
    /// <returns>The Key Vault secret name.</returns>
    public static string GhExp(string oid) => $"gh-exp-{oid}";

    /// <summary>Per-source webhook HMAC signing key secret name.</summary>
    /// <param name="source">The webhook source key.</param>
    /// <returns>The Key Vault secret name.</returns>
    public static string WebhookSign(string source) => $"webhook-sign-{source}";

    /// <summary>HMAC signing key for state/approval tokens.</summary>
    public const string HmacSigningKey = "hmac-signing-key";

    /// <summary>The GitHub OAuth app client secret.</summary>
    public const string GitHubClientSecret = "github-client-secret";

    /// <summary>SMTP password used by approver notifications.</summary>
    public const string SmtpPassword = "smtp-password";
}
