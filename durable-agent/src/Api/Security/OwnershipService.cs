using DurableAgent.Contracts;
using DurableAgent.Shared.Cosmos;

namespace DurableAgent.Api.Security;

/// <summary>
/// Ownership checks for conversation-scoped routes (spec §6.2). A conversation is owned when a
/// summary exists in the owner's Cosmos partition; otherwise the caller gets <c>403</c>.
/// </summary>
public sealed class OwnershipService
{
    private readonly IConversationStore _store;

    /// <summary>Initializes the service.</summary>
    /// <param name="store">The conversation store.</param>
    public OwnershipService(IConversationStore store) => _store = store;

    /// <summary>Returns the owned conversation summary, or <see langword="null"/> if not owned.</summary>
    /// <param name="ownerOid">The caller's object id.</param>
    /// <param name="conversationId">The conversation id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The summary when owned; otherwise <see langword="null"/>.</returns>
    public Task<ConversationSummary?> GetOwnedAsync(string ownerOid, string conversationId, CancellationToken ct) =>
        _store.GetAsync(ownerOid, conversationId, ct);
}
