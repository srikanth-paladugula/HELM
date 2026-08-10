namespace DurableAgent.Shared.Tokens;

/// <summary>
/// Serializes per-<c>oid</c> token refresh (spec §7.3, §9.2). The full implementation is backed by
/// the durable <c>TokenLeaseEntity</c> (Phase 3); this hook lets the broker in <c>Shared</c> stay
/// free of a Durable Task dependency.
/// </summary>
public interface ITokenLeaseGate
{
    /// <summary>Attempts to acquire the refresh lease for a user.</summary>
    /// <param name="oid">Entra object id of the user.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns><see langword="true"/> if the lease was acquired.</returns>
    public Task<bool> TryAcquireAsync(string oid, CancellationToken ct);

    /// <summary>Releases the refresh lease for a user.</summary>
    /// <param name="oid">Entra object id of the user.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when the lease is released.</returns>
    public Task ReleaseAsync(string oid, CancellationToken ct);
}

/// <summary>
/// Refreshes a per-user GitHub token at the GitHub token endpoint (spec §7.3). Implemented in the
/// <c>Linking</c> project (Phase 7); referenced here as a hook so the broker skeleton compiles.
/// </summary>
public interface IGitHubTokenRefresher
{
    /// <summary>Refreshes the user's GitHub token and persists the new secrets to Key Vault.</summary>
    /// <param name="oid">Entra object id of the user.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The freshly issued access token.</returns>
    public Task<string> RefreshAsync(string oid, CancellationToken ct);
}

/// <summary>
/// Owns per-<c>oid</c> GitHub tokens (spec §7.3). Layers on top of <c>ISecretProvider</c>; the raw
/// token only ever lives in activity-local memory and is never logged or placed on a boundary (§16).
/// </summary>
public interface ITokenBroker
{
    /// <summary>Returns a usable GitHub access token for the user, refreshing under lease if needed.</summary>
    /// <param name="oid">Entra object id of the user.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A valid GitHub access token.</returns>
    public Task<string> GetUsableTokenAsync(string oid, CancellationToken ct);
}
