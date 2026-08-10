using DurableAgent.Shared.Correlation;

namespace DurableAgent.Shared.Http;

/// <summary>
/// A <see cref="DelegatingHandler"/> that joins outbound calls to the unified trace (spec §14.4,
/// §15.5). It stamps the mandatory correlation ids as headers and forwards the replay-stable
/// idempotency key (when present) as <c>Idempotency-Key</c>. W3C <c>traceparent</c> is propagated
/// automatically by the runtime from <see cref="System.Diagnostics.Activity.Current"/>.
/// </summary>
public sealed class CorrelationPropagationHandler : DelegatingHandler
{
    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var c = CorrelationContext.Current;
        SetHeader(request, "x-conversation-id", c.ConversationId);
        SetHeader(request, "x-instance-id", c.InstanceId);
        SetHeader(request, "x-turn-id", c.TurnId);

        if (request.Options.TryGetValue(AgentHttpDefaults.IdempotencyKey, out var key) && !string.IsNullOrEmpty(key))
        {
            SetHeader(request, "Idempotency-Key", key);
        }

        return base.SendAsync(request, cancellationToken);
    }

    private static void SetHeader(HttpRequestMessage request, string name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            request.Headers.Remove(name);
            request.Headers.TryAddWithoutValidation(name, value);
        }
    }
}
