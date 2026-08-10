namespace DurableAgent.Shared.Http;

/// <summary>Well-known keys for per-request options on outbound <see cref="HttpRequestMessage"/>s.</summary>
public static class AgentHttpDefaults
{
    /// <summary>
    /// Request option carrying the replay-stable idempotency key. When set, the correlation
    /// handler forwards it as an <c>Idempotency-Key</c> header so downstream services can dedupe.
    /// </summary>
    public static readonly HttpRequestOptionsKey<string> IdempotencyKey = new("DurableAgent.IdempotencyKey");
}
