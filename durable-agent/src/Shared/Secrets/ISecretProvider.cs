using System.Threading;

namespace DurableAgent.Shared.Secrets;

/// <summary>
/// Reads non-user secrets directly from Key Vault with an in-memory cache (spec §14.5). Per-<c>oid</c>
/// GitHub tokens are owned by <c>ITokenBroker</c> (§7.3), which layers on top of this. Secret names
/// come from <c>SecretNames</c> (§3.7); values are never logged.
/// </summary>
public interface ISecretProvider
{
    /// <summary>Gets a secret value, or <see langword="null"/> if it does not exist.</summary>
    /// <param name="name">The Key Vault secret name (from <c>SecretNames</c>).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The secret value, or <see langword="null"/> when absent.</returns>
    public Task<string?> GetAsync(string name, CancellationToken ct);

    /// <summary>Gets a required secret value, throwing when it is absent.</summary>
    /// <param name="name">The Key Vault secret name (from <c>SecretNames</c>).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The secret value.</returns>
    public Task<string> GetRequiredAsync(string name, CancellationToken ct);

    /// <summary>
    /// Forces the cached value for the named secret to be evicted immediately so the next call
    /// fetches a fresh value from Key Vault. Use this after a forced rotation or security event.
    /// </summary>
    /// <param name="name">The Key Vault secret name (from <c>SecretNames</c>).</param>
    public void Invalidate(string name);
}
