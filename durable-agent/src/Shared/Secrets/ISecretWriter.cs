namespace DurableAgent.Shared.Secrets;

/// <summary>
/// Writes secrets to Key Vault (spec §7.2). Separate from <see cref="ISecretProvider"/> (read-only)
/// so read paths never carry write permissions. Used by the linking flow to persist per-user GitHub
/// tokens. Never logs values.
/// </summary>
public interface ISecretWriter
{
    /// <summary>Sets a secret value.</summary>
    /// <param name="name">The Key Vault secret name (from <c>SecretNames</c>).</param>
    /// <param name="value">The secret value.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when the secret is written.</returns>
    public Task SetAsync(string name, string value, CancellationToken ct);
}
