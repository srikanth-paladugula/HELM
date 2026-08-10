using System.Threading.RateLimiting;
using DurableAgent.Shared.Options;
using Microsoft.Extensions.Caching.Memory;

namespace DurableAgent.Api.Security;

/// <summary>
/// Per-source sliding-window rate limiter and circuit breaker for inbound webhook calls (spec §F1).
/// The rate limiter enforces a call cap per source per window; the circuit breaker trips after
/// <see cref="RateLimitOptions.WebhookCircuitBreakerFailureThreshold"/> cumulative HMAC auth
/// failures and remains open for <see cref="RateLimitOptions.WebhookCircuitBreakerCooldownSeconds"/>
/// seconds before resetting.
///
/// State and limiter instances are stored in <see cref="IMemoryCache"/> with a sliding expiry of
/// <c>2 × WebhookWindowSeconds</c> so idle sources are automatically evicted and their limiters
/// disposed. This prevents the unbounded-dictionary memory-leak present in a
/// <see cref="System.Collections.Concurrent.ConcurrentDictionary{TKey,TValue}"/>-based design.
///
/// Thread-safety: failure count and trip-expiry are updated via <see cref="Interlocked"/> operations
/// so concurrent calls from multiple API replicas are handled without locks.
/// </summary>
public sealed class WebhookCircuitBreaker
{
    private sealed class SourceState
    {
        /// <summary>Cumulative HMAC failure count (Interlocked-accessed).</summary>
        public int FailureCount;

        /// <summary>UTC ticks at which the cooldown expires; 0 = not tripped (Interlocked-accessed).</summary>
        public long TripExpiryTicks;
    }

    private readonly IMemoryCache _cache;
    private readonly TimeProvider _time;

    /// <summary>Initializes the circuit breaker.</summary>
    /// <param name="cache">The shared memory cache used to store per-source state and limiters.</param>
    /// <param name="time">The time provider (injected for testability).</param>
    public WebhookCircuitBreaker(IMemoryCache cache, TimeProvider time)
    {
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <summary>
    /// Attempts to acquire a rate-limit slot for the source. Returns <see langword="false"/> when
    /// the source is circuit-broken (in cooldown) or has exceeded its call-rate limit.
    /// </summary>
    public bool TryAcquire(string source, RateLimitOptions opts)
    {
        var state = GetOrCreateState(source, opts);

        var expiryTicks = Interlocked.Read(ref state.TripExpiryTicks);
        if (expiryTicks != 0)
        {
            if (_time.GetUtcNow().UtcTicks < expiryTicks)
            {
                return false; // Still in cooldown.
            }

            // Cooldown elapsed — atomically reset only if our read value is still current.
            // If another thread already reset (CAS fails), that's fine — the breaker is open.
            if (Interlocked.CompareExchange(ref state.TripExpiryTicks, 0L, expiryTicks) == expiryTicks)
            {
                Interlocked.Exchange(ref state.FailureCount, 0);
            }
        }

        using var lease = GetOrCreateLimiter(source, opts).AttemptAcquire(permitCount: 1);
        return lease.IsAcquired;
    }

    /// <summary>
    /// Records a cumulative HMAC auth failure for a source. Trips the circuit breaker when
    /// <see cref="RateLimitOptions.WebhookCircuitBreakerFailureThreshold"/> is reached, blocking
    /// the source for the configured cooldown period.
    /// </summary>
    public void RecordFailure(string source, RateLimitOptions opts)
    {
        var state = GetOrCreateState(source, opts);
        var count = Interlocked.Increment(ref state.FailureCount);
        if (count >= opts.WebhookCircuitBreakerFailureThreshold)
        {
            var expiry = _time.GetUtcNow().AddSeconds(opts.WebhookCircuitBreakerCooldownSeconds).UtcTicks;
            // Only set the expiry if not already tripped (first thread wins).
            Interlocked.CompareExchange(ref state.TripExpiryTicks, expiry, 0L);
        }
    }

    private SourceState GetOrCreateState(string source, RateLimitOptions opts)
    {
        var key = $"wcb:state:{source}";
        if (_cache.TryGetValue(key, out SourceState? existing) && existing is not null)
        {
            return existing;
        }

        var state = new SourceState();
        _cache.Set(key, state, new MemoryCacheEntryOptions
        {
            SlidingExpiration = TimeSpan.FromSeconds(opts.WebhookWindowSeconds * 2),
        });
        return state;
    }

    private SlidingWindowRateLimiter GetOrCreateLimiter(string source, RateLimitOptions opts)
    {
        var key = $"wcb:limiter:{source}";
        if (_cache.TryGetValue(key, out SlidingWindowRateLimiter? existing) && existing is not null)
        {
            return existing;
        }

        var limiter = new SlidingWindowRateLimiter(new SlidingWindowRateLimiterOptions
        {
            PermitLimit = opts.WebhookRequestsPerWindowPerSource,
            Window = TimeSpan.FromSeconds(opts.WebhookWindowSeconds),
            SegmentsPerWindow = 4,
            AutoReplenishment = true,
            QueueProcessingOrder = QueueProcessingOrder.NewestFirst,
            QueueLimit = 0,
        });

        _cache.Set(key, limiter, new MemoryCacheEntryOptions
        {
            SlidingExpiration = TimeSpan.FromSeconds(opts.WebhookWindowSeconds * 2),
        }.RegisterPostEvictionCallback((_, v, _, _) =>
            (v as SlidingWindowRateLimiter)?.Dispose()));

        return limiter;
    }
}
