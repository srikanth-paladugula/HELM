using System.Globalization;
using DurableAgent.Contracts;
using DurableAgent.Shared.Secrets;

namespace DurableAgent.Shared.Tokens;

/// <summary>
/// Skeleton <see cref="ITokenBroker"/> implementing the §7.3 read/lease/refresh flow: return the
/// cached token while it is comfortably unexpired, otherwise serialize a refresh via
/// <see cref="ITokenLeaseGate"/> and delegate the actual GitHub exchange to
/// <see cref="IGitHubTokenRefresher"/>. The refresher and lease gate are wired in later phases.
/// </summary>
public sealed class TokenBroker : ITokenBroker
{
    private static readonly TimeSpan RefreshSkew = TimeSpan.FromMinutes(2);

    private readonly ISecretProvider _secrets;
    private readonly ITokenLeaseGate _lease;
    private readonly IGitHubTokenRefresher _refresher;
    private readonly TimeProvider _time;

    /// <summary>Initializes the broker.</summary>
    /// <param name="secrets">The secret provider for reading token/exp secrets.</param>
    /// <param name="lease">The per-user refresh lease gate.</param>
    /// <param name="refresher">The GitHub token refresher.</param>
    /// <param name="time">Time provider (injectable for tests).</param>
    public TokenBroker(
        ISecretProvider secrets,
        ITokenLeaseGate lease,
        IGitHubTokenRefresher refresher,
        TimeProvider time)
    {
        _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
        _lease = lease ?? throw new ArgumentNullException(nameof(lease));
        _refresher = refresher ?? throw new ArgumentNullException(nameof(refresher));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <inheritdoc />
    public async Task<string> GetUsableTokenAsync(string oid, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(oid);

        if (await IsFreshAsync(oid, ct).ConfigureAwait(false))
        {
            return await ReadTokenAsync(oid, ct).ConfigureAwait(false);
        }

        if (!await _lease.TryAcquireAsync(oid, ct).ConfigureAwait(false))
        {
            // Another turn is refreshing; fall back to the current (soon-to-expire) token.
            return await ReadTokenAsync(oid, ct).ConfigureAwait(false);
        }

        try
        {
            // Double-checked: another holder may have refreshed while we waited.
            if (await IsFreshAsync(oid, ct).ConfigureAwait(false))
            {
                return await ReadTokenAsync(oid, ct).ConfigureAwait(false);
            }

            return await _refresher.RefreshAsync(oid, ct).ConfigureAwait(false);
        }
        finally
        {
            await _lease.ReleaseAsync(oid, ct).ConfigureAwait(false);
        }
    }

    private async Task<bool> IsFreshAsync(string oid, CancellationToken ct)
    {
        var expRaw = await _secrets.GetAsync(SecretNames.GhExp(oid), ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(expRaw) ||
            !DateTimeOffset.TryParse(expRaw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var exp))
        {
            return false;
        }

        return exp > _time.GetUtcNow() + RefreshSkew;
    }

    private async Task<string> ReadTokenAsync(string oid, CancellationToken ct)
    {
        return await _secrets.GetAsync(SecretNames.GhToken(oid), ct).ConfigureAwait(false)
            ?? throw new ReLinkRequiredException(oid);
    }
}
