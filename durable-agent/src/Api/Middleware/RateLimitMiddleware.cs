using System.Threading.RateLimiting;
using DurableAgent.Api.Security;
using DurableAgent.Shared.Options;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace DurableAgent.Api.Middleware;

/// <summary>
/// Sliding-window rate limiter applied to every authenticated API call (spec §F1). One per-<c>oid</c>
/// limiter is created lazily and stored in <see cref="IMemoryCache"/> with a sliding expiry of
/// <c>2 × WindowSeconds</c> so idle-user entries are automatically evicted and their limiters
/// disposed — preventing the unbounded memory growth of a long-lived dictionary. The limits are
/// read from <see cref="RateLimitOptions"/> which is bound to Azure App Configuration and
/// refreshable at runtime via <see cref="IOptionsMonitor{T}"/>. A user whose cache entry has
/// expired will pick up current option values when their entry is recreated.
///
/// Webhook calls are NOT handled here — they are governed by the per-source
/// <see cref="WebhookCircuitBreaker"/> which runs inside the webhook endpoint.
/// </summary>
public sealed class RateLimitMiddleware : IMiddleware
{
    private readonly IMemoryCache _cache;
    private readonly IOptionsMonitor<RateLimitOptions> _optionsMonitor;

    /// <summary>Initializes the middleware.</summary>
    /// <param name="cache">The shared memory cache used for per-user limiter storage.</param>
    /// <param name="optionsMonitor">Live rate-limit options (refreshed from App Configuration).</param>
    public RateLimitMiddleware(IMemoryCache cache, IOptionsMonitor<RateLimitOptions> optionsMonitor)
    {
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _optionsMonitor = optionsMonitor ?? throw new ArgumentNullException(nameof(optionsMonitor));
    }

    /// <inheritdoc />
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var opts = _optionsMonitor.CurrentValue;
        if (!opts.Enabled)
        {
            await next(context);
            return;
        }

        // Only rate-limit authenticated requests (anonymous routes such as /health and webhooks are
        // handled separately). Unauthenticated calls fail at the AuthZ layer before reaching business
        // routes, so we skip the limiter here to avoid stale oid lookups.
        var oid = context.User.Oid();
        if (oid is null)
        {
            await next(context);
            return;
        }

        using RateLimitLease lease = GetOrCreateLimiter(oid, opts).AttemptAcquire(permitCount: 1);

        if (lease.IsAcquired)
        {
            await next(context);
            return;
        }

        // Limiter exhausted — return 429 with a Retry-After hint.
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers["Retry-After"] = opts.WindowSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        await context.Response.WriteAsJsonAsync(new
        {
            type = "https://errors.agent/rate-limit-exceeded",
            title = "Too Many Requests",
            status = 429,
            detail = $"Rate limit exceeded. Retry after {opts.WindowSeconds} seconds.",
        });
    }

    private SlidingWindowRateLimiter GetOrCreateLimiter(string oid, RateLimitOptions opts)
    {
        var key = $"rl::{oid}";
        if (_cache.TryGetValue(key, out SlidingWindowRateLimiter? existing) && existing is not null)
        {
            return existing;
        }

        // Create a new limiter with the current options. The cache entry has a sliding expiry so
        // users who become inactive are evicted; the eviction callback disposes the limiter. When a
        // user's entry is recreated (after eviction or first access) they get the current option values.
        var limiter = new SlidingWindowRateLimiter(new SlidingWindowRateLimiterOptions
        {
            PermitLimit = opts.ApiRequestsPerWindowPerOid,
            Window = TimeSpan.FromSeconds(opts.WindowSeconds),
            SegmentsPerWindow = 4,
            AutoReplenishment = true,
            QueueProcessingOrder = QueueProcessingOrder.NewestFirst,
            QueueLimit = 0, // no queuing — reject immediately
        });

        _cache.Set(key, limiter, new MemoryCacheEntryOptions
        {
            SlidingExpiration = TimeSpan.FromSeconds(opts.WindowSeconds * 2),
        }.RegisterPostEvictionCallback((_, v, _, _) =>
            (v as SlidingWindowRateLimiter)?.Dispose()));

        return limiter;
    }
}

