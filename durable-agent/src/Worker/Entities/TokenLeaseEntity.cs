using Microsoft.DurableTask.Entities;

namespace DurableAgent.Worker.Entities;

/// <summary>
/// Per-<c>oid</c> refresh-lease state (spec §9.2). Single-threaded per user; a held lease auto-expires
/// after the TTL so a crashed holder cannot block refresh forever.
/// </summary>
public sealed class TokenLeaseState
{
    /// <summary>The default stale-lease expiry.</summary>
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromSeconds(60);

    /// <summary>Whether the lease is currently held.</summary>
    public bool Held { get; set; }

    /// <summary>When the lease was acquired (UTC), if held.</summary>
    public DateTimeOffset? HeldAtUtc { get; set; }

    /// <summary>Attempts to acquire the lease, honoring stale-lease expiry.</summary>
    /// <param name="nowUtc">The current UTC time.</param>
    /// <param name="ttl">How long a held lease remains valid before it is considered stale.</param>
    /// <returns><see langword="true"/> if the lease was acquired.</returns>
    public bool Acquire(DateTimeOffset nowUtc, TimeSpan ttl)
    {
        if (Held && HeldAtUtc is { } at && nowUtc - at < ttl)
        {
            return false;
        }

        Held = true;
        HeldAtUtc = nowUtc;
        return true;
    }

    /// <summary>Releases the lease.</summary>
    public void Release()
    {
        Held = false;
        HeldAtUtc = null;
    }
}

/// <summary>Durable entity wrapper over <see cref="TokenLeaseState"/> (spec §9.2).</summary>
public sealed class TokenLeaseEntity : TaskEntity<TokenLeaseState>
{
    /// <inheritdoc />
    protected override TokenLeaseState InitializeState(TaskEntityOperation entityOperation) => new();

    /// <summary>Attempts to acquire the refresh lease.</summary>
    /// <returns><see langword="true"/> if acquired.</returns>
    public bool Acquire() => State.Acquire(DateTimeOffset.UtcNow, TokenLeaseState.DefaultTtl);

    /// <summary>Releases the refresh lease.</summary>
    public void Release() => State.Release();
}
