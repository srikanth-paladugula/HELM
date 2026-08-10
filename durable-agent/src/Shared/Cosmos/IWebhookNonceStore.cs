namespace DurableAgent.Shared.Cosmos;

/// <summary>
/// Durable nonce store for webhook replay prevention (spec §F3). Persists per-source delivery ids
/// in Cosmos with a TTL so that replays within the tolerance window are rejected even across
/// process restarts and multiple API replicas. Container: <c>webhook-nonces</c> (PK
/// <c>/source</c>, TTL enabled on the container).
/// </summary>
public interface IWebhookNonceStore
{
    /// <summary>
    /// Records a delivery id and returns whether it is new.
    /// </summary>
    /// <param name="source">The webhook source key (e.g. <c>github</c>).</param>
    /// <param name="deliveryId">The provider-supplied delivery id from the request header.</param>
    /// <param name="ttl">How long to retain the nonce (should be <c>2 × tolerance window</c>).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>
    /// <see langword="true"/> when the delivery id is new (not a replay); <see langword="false"/>
    /// when the id was already seen within the TTL window.
    /// </returns>
    public Task<bool> TryRecordAsync(string source, string deliveryId, TimeSpan ttl, CancellationToken ct);
}
