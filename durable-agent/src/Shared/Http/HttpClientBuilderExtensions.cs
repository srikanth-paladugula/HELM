using DurableAgent.Shared.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;

namespace DurableAgent.Shared.Http;

/// <summary>Extensions that apply the standard agent HTTP resilience + correlation pipeline (spec §14.4).</summary>
public static class HttpClientBuilderExtensions
{
    /// <summary>
    /// Adds the egress allow-list and correlation/idempotency handlers plus the standard resilience
    /// handler (per-attempt/total timeout, bounded retry with jitter, circuit breaker) to a typed
    /// <see cref="IHttpClientBuilder"/>. Tuning binds from <c>Http:StandardResilience</c> (§18).
    /// </summary>
    /// <param name="builder">The typed HTTP client builder.</param>
    /// <returns>The same builder for chaining.</returns>
    public static IHttpClientBuilder AddAgentResilience(this IHttpClientBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddTransient<EgressAllowListHandler>();
        builder.Services.TryAddTransient<CorrelationPropagationHandler>();

        builder
            .AddHttpMessageHandler<EgressAllowListHandler>()
            .AddHttpMessageHandler<CorrelationPropagationHandler>();

        var pipeline = builder.AddStandardResilienceHandler();
        builder.Services
            .AddOptions<HttpStandardResilienceOptions>(pipeline.PipelineName)
            .Configure<IOptions<HttpOptions>>((options, httpOptions) =>
            {
                var h = httpOptions.Value.StandardResilience;
                options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(h.AttemptTimeoutSeconds);
                options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(h.TotalRequestTimeoutSeconds);
                options.Retry.MaxRetryAttempts = h.RetryMaxAttempts;
                options.CircuitBreaker.FailureRatio = h.CircuitBreakerFailureRatio;
                // Keep the breaker sampling window valid relative to the per-attempt timeout.
                options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(Math.Max(h.AttemptTimeoutSeconds * 2, 30));
            });

        return builder;
    }
}
