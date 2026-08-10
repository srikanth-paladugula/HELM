using DurableAgent.Contracts;

namespace DurableAgent.Shared.Cosmos;

/// <summary>
/// The conversation list/metadata + ownership store (spec §14.7). Backed by the Cosmos
/// <c>conversations</c> container (PK <c>/ownerOid</c>); "list my conversations" is a single-partition
/// query. Subsumes the former <c>IConversationDirectory</c> ownership lookups (§6.2).
/// </summary>
public interface IConversationStore
{
    /// <summary>Inserts or updates a conversation summary.</summary>
    /// <param name="conversation">The conversation summary.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when the upsert is done.</returns>
    public Task UpsertAsync(ConversationSummary conversation, CancellationToken ct);

    /// <summary>Gets a conversation summary, enforcing ownership by partition.</summary>
    /// <param name="ownerOid">Entra object id of the owner.</param>
    /// <param name="conversationId">The conversation id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The summary, or <see langword="null"/> if not found for this owner.</returns>
    public Task<ConversationSummary?> GetAsync(string ownerOid, string conversationId, CancellationToken ct);

    /// <summary>Lists the owner's conversations, newest activity first, paginated.</summary>
    /// <param name="ownerOid">Entra object id of the owner.</param>
    /// <param name="cursor">Opaque continuation cursor, or <see langword="null"/> for the first page.</param>
    /// <param name="limit">Max items per page.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A page of conversation summaries.</returns>
    public Task<Page<ConversationSummary>> ListAsync(string ownerOid, string? cursor, int limit, CancellationToken ct);

    /// <summary>Deletes a conversation summary.</summary>
    /// <param name="ownerOid">Entra object id of the owner.</param>
    /// <param name="conversationId">The conversation id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when the delete is done.</returns>
    public Task DeleteAsync(string ownerOid, string conversationId, CancellationToken ct);

    /// <summary>
    /// Looks up a conversation by id without requiring the owner partition key. Used only by the
    /// webhook ingress path (§F8) to verify that the inbound source is in
    /// <see cref="ConversationSummary.AllowedWebhookSources"/>. Not an ownership check.
    /// </summary>
    /// <param name="conversationId">The conversation id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The summary, or <see langword="null"/> if the conversation does not exist.</returns>
    public Task<ConversationSummary?> GetByIdAsync(string conversationId, CancellationToken ct);
}

/// <summary>
/// The transcript store (spec §14.7). Backed by the Cosmos <c>messages</c> container
/// (PK <c>/conversationId</c>); appends are idempotent upserts keyed by <c>{turnId}-{role}</c> (C2).
/// </summary>
public interface ITranscriptStore
{
    /// <summary>Idempotently appends a message to the transcript.</summary>
    /// <param name="message">The message record (its <c>Id</c> makes the upsert idempotent).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when the append is done.</returns>
    public Task AppendAsync(MessageRecord message, CancellationToken ct);

    /// <summary>Reads a page of the transcript, ordered by index.</summary>
    /// <param name="conversationId">The conversation id.</param>
    /// <param name="cursor">Opaque continuation cursor, or <see langword="null"/> for the first page.</param>
    /// <param name="limit">Max items per page.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A page of message records.</returns>
    public Task<Page<MessageRecord>> ReadAsync(string conversationId, string? cursor, int limit, CancellationToken ct);

    /// <summary>Deletes all messages of a conversation.</summary>
    /// <param name="conversationId">The conversation id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when the messages are deleted.</returns>
    public Task DeleteConversationAsync(string conversationId, CancellationToken ct);
}
