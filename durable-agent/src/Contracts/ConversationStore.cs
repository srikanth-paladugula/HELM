namespace DurableAgent.Contracts;

/// <summary>
/// A conversation's list/metadata record in the Cosmos <c>conversations</c> container
/// (spec §4.9, §14.7). Partitioned by <c>OwnerOid</c>.
/// </summary>
/// <param name="ConversationId">The conversation id.</param>
/// <param name="OwnerOid">Entra object id of the owner (partition key).</param>
/// <param name="Title">Human-friendly title (derived from the first user message by default).</param>
/// <param name="Status">Lifecycle status: <c>active</c>, <c>dormant</c>, or <c>terminated</c>.</param>
/// <param name="CreatedAt">When the conversation was created.</param>
/// <param name="LastActivityAt">When the conversation last had activity.</param>
/// <param name="TurnCount">Number of turns so far.</param>
/// <param name="AllowedWebhookSources">
/// Webhook source keys authorised to wake this conversation (§F8). When empty all sources are
/// blocked from raising events. Set at conversation start for known external integrations.
/// </param>
public record ConversationSummary(
    string ConversationId, string OwnerOid, string? Title,
    string Status, DateTimeOffset CreatedAt, DateTimeOffset LastActivityAt, int TurnCount,
    IReadOnlyList<string>? AllowedWebhookSources = null);

/// <summary>
/// One transcript message in the Cosmos <c>messages</c> container (spec §4.9, §14.7). Partitioned by
/// <c>ConversationId</c>; <c>Id = "{turnId}-{role}"</c> makes appends an idempotent upsert (C2).
/// </summary>
/// <param name="Id">Stable document id (<c>{turnId}-{role}</c>).</param>
/// <param name="ConversationId">The conversation id (partition key).</param>
/// <param name="Index">Monotonic message order index.</param>
/// <param name="Role">Message role: <c>user</c>, <c>assistant</c>, or <c>system</c>.</param>
/// <param name="Body">The message body payload (large text resolves to a blob-backed <see cref="PayloadRef"/>).</param>
/// <param name="At">When the message was recorded.</param>
public record MessageRecord(
    string Id, string ConversationId, int Index, string Role,
    PayloadRef Body, DateTimeOffset At);

/// <summary>A single page of results with an opaque continuation cursor (spec §4.9).</summary>
/// <typeparam name="T">The item type.</typeparam>
/// <param name="Items">The items in this page.</param>
/// <param name="Cursor">An opaque continuation token, or null when there are no more pages.</param>
public record Page<T>(IReadOnlyList<T> Items, string? Cursor);
