using System.Collections.Concurrent;
using DurableAgent.Shared.Options;
using Microsoft.Extensions.Options;

namespace DurableAgent.Shared.Concurrency;

/// <summary>
/// A per-<c>oid</c> in-flight concurrency cap (spec Appendix C / 13a). Bounds how many turns a single
/// user can run at once; excess acquisitions are rejected (surfaced as a 429/too-many). Complements
/// the model/Copilot rate-limit backoff handled in <c>RunAgentTurn</c>.
/// </summary>
public sealed class PerUserConcurrencyLimiter
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);
    private readonly int _max;

    /// <summary>Initializes the limiter from options.</summary>
    /// <param name="options">Limits options carrying the per-user cap.</param>
    public PerUserConcurrencyLimiter(IOptions<LimitsOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _max = Math.Max(1, options.Value.MaxConcurrentTurnsPerOid);
    }

    /// <summary>Attempts to reserve an in-flight slot for a user (non-blocking).</summary>
    /// <param name="oid">Entra object id.</param>
    /// <returns><see langword="true"/> if a slot was acquired; <see langword="false"/> if at capacity.</returns>
    public bool TryAcquire(string oid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(oid);
        var gate = _gates.GetOrAdd(oid, _ => new SemaphoreSlim(_max, _max));
        return gate.Wait(0);
    }

    /// <summary>Releases a previously acquired slot.</summary>
    /// <param name="oid">Entra object id.</param>
    public void Release(string oid)
    {
        if (_gates.TryGetValue(oid, out var gate))
        {
            gate.Release();
        }
    }
}
