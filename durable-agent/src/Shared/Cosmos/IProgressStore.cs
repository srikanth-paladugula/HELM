using DurableAgent.Contracts;

namespace DurableAgent.Shared.Cosmos;

/// <summary>
/// The intra-turn progress/activity store (spec §13.2). Backed by the Cosmos <c>progress</c>
/// container (PK <c>/conversationId</c>, container TTL). Appends are idempotent upserts keyed by
/// <see cref="ProgressEvent.Id"/>. Reads tail by <see cref="ProgressEvent.Seq"/> so the API can relay
/// only-new events to the client. Metadata only — never tool bodies or secrets (§15.4, §16).
/// </summary>
public interface IProgressStore
{
    /// <summary>Idempotently appends a progress event.</summary>
    /// <param name="progress">The progress event (its <c>Id</c> makes the upsert idempotent).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when the append is done.</returns>
    public Task AppendAsync(ProgressEvent progress, CancellationToken ct);

    /// <summary>Lists progress events for a conversation with <c>Seq &gt; afterSeq</c>, ordered ascending.</summary>
    /// <param name="conversationId">The conversation id.</param>
    /// <param name="afterSeq">Return only events after this sequence (0 for all).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The ordered progress events.</returns>
    public Task<IReadOnlyList<ProgressEvent>> ListAsync(string conversationId, long afterSeq, CancellationToken ct);

    /// <summary>Deletes all progress for a conversation (GDPR purge, §F).</summary>
    /// <param name="conversationId">The conversation id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when the delete is done.</returns>
    public Task DeleteConversationAsync(string conversationId, CancellationToken ct);
}
