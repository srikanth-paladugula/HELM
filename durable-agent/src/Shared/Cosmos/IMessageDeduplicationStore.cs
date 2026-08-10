namespace DurableAgent.Shared.Cosmos;

/// <summary>
/// Cosmos-backed overflow deduplication store for conversation client message ids (spec §F6).
/// Used as a fallback when the in-entity ring (<c>MaxSeenClientMsgIds = 200</c>) approaches
/// saturation. Container: <c>message-dedup</c> (PK <c>/conversationId</c>, TTL enabled).
/// </summary>
/// <remarks>
/// Design assumption: the in-entity ring covers the first 200 messages per instance, which is
/// sufficient for typical agent use. Conversations that exceed 180 messages additionally consult
/// this store to prevent dedup ring wrap-around from allowing replays.
/// </remarks>
public interface IMessageDeduplicationStore
{
    /// <summary>
    /// Returns whether the client message id is a duplicate for the given conversation; records it
    /// as seen if new.
    /// </summary>
    /// <param name="conversationId">The conversation id.</param>
    /// <param name="clientMsgId">The client-supplied message id.</param>
    /// <param name="ttl">How long to retain the record (should match the conversation TTL).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>
    /// <see langword="true"/> when the id was already seen (replay); <see langword="false"/> when
    /// the id is new and has been recorded.
    /// </returns>
    public Task<bool> IsDuplicateAsync(string conversationId, string clientMsgId, TimeSpan ttl, CancellationToken ct);
}
