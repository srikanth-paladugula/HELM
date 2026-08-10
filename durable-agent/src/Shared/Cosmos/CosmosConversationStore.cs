using DurableAgent.Contracts;
using DurableAgent.Shared.Options;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Options;

namespace DurableAgent.Shared.Cosmos;

/// <summary>
/// <see cref="IConversationStore"/> over the Cosmos <c>conversations</c> container via Managed
/// Identity (spec §14.7). The Cosmos document id is the conversation id; the partition key is
/// <c>ownerOid</c>.
/// </summary>
public sealed class CosmosConversationStore : IConversationStore
{
    private readonly Container _container;

    /// <summary>Initializes the store.</summary>
    /// <param name="client">The shared Cosmos client.</param>
    /// <param name="options">Cosmos options carrying database/container names.</param>
    public CosmosConversationStore(CosmosClient client, IOptions<CosmosOptions> options)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        _container = client.GetContainer(options.Value.Database, options.Value.ConversationsContainer);
    }

    /// <inheritdoc />
    public async Task UpsertAsync(ConversationSummary conversation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        var doc = ConversationDoc.From(conversation);
        await _container.UpsertItemAsync(doc, new PartitionKey(conversation.OwnerOid), cancellationToken: ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ConversationSummary?> GetAsync(string ownerOid, string conversationId, CancellationToken ct)
    {
        try
        {
                ItemResponse<ConversationDoc> resp = await _container
                    .ReadItemAsync<ConversationDoc>(conversationId, new PartitionKey(ownerOid), cancellationToken: ct)
                    .ConfigureAwait(false);
            return resp.Resource.ToSummary();
        }
        catch (CosmosException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<Page<ConversationSummary>> ListAsync(string ownerOid, string? cursor, int limit, CancellationToken ct)
    {
        var query = new QueryDefinition("SELECT * FROM c WHERE c.ownerOid = @oid ORDER BY c.lastActivityAt DESC")
            .WithParameter("@oid", ownerOid);

        using FeedIterator<ConversationDoc> iterator = _container.GetItemQueryIterator<ConversationDoc>(
            query,
            continuationToken: cursor,
            requestOptions: new QueryRequestOptions { PartitionKey = new PartitionKey(ownerOid), MaxItemCount = limit });

        var items = new List<ConversationSummary>();
        string? next = null;
        if (iterator.HasMoreResults)
        {
            FeedResponse<ConversationDoc> resp = await iterator.ReadNextAsync(ct).ConfigureAwait(false);
            foreach (var doc in resp)
            {
                items.Add(doc.ToSummary());
            }

            next = resp.ContinuationToken;
        }

        return new Page<ConversationSummary>(items, next);
    }

    /// <inheritdoc />
    public async Task DeleteAsync(string ownerOid, string conversationId, CancellationToken ct)
    {
        try
        {
            await _container.DeleteItemAsync<ConversationDoc>(conversationId, new PartitionKey(ownerOid), cancellationToken: ct).ConfigureAwait(false);
        }
        catch (CosmosException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // Idempotent delete.
        }
    }

    /// <inheritdoc />
    public async Task<ConversationSummary?> GetByIdAsync(string conversationId, CancellationToken ct)
    {
        // Cross-partition query — used only by the webhook ingress path (§F8).
        var query = new QueryDefinition("SELECT * FROM c WHERE c.conversationId = @id")
            .WithParameter("@id", conversationId);
        using FeedIterator<ConversationDoc> it = _container.GetItemQueryIterator<ConversationDoc>(
            query, requestOptions: new QueryRequestOptions { MaxItemCount = 1 });
        if (it.HasMoreResults)
        {
            FeedResponse<ConversationDoc> page = await it.ReadNextAsync(ct).ConfigureAwait(false);
            foreach (var doc in page)
            {
                return doc.ToSummary();
            }
        }

        return null;
    }

    /// <summary>Cosmos document shape for a conversation (adds the <c>id</c> system property).</summary>
    /// <param name="Id">Cosmos document id (equals the conversation id).</param>
    /// <param name="ConversationId">The conversation id.</param>
    /// <param name="OwnerOid">Partition key: owner object id.</param>
    /// <param name="Title">Human-friendly title.</param>
    /// <param name="Status">Lifecycle status.</param>
    /// <param name="CreatedAt">Creation timestamp.</param>
    /// <param name="LastActivityAt">Last-activity timestamp.</param>
    /// <param name="TurnCount">Turn count.</param>
    /// <param name="AllowedWebhookSources">Authorised webhook source keys (§F8).</param>
    internal sealed record ConversationDoc(
        string Id, string ConversationId, string OwnerOid, string? Title,
        string Status, DateTimeOffset CreatedAt, DateTimeOffset LastActivityAt, int TurnCount,
        IReadOnlyList<string>? AllowedWebhookSources = null)
    {
        public static ConversationDoc From(ConversationSummary c) => new(
            c.ConversationId, c.ConversationId, c.OwnerOid, c.Title,
            c.Status, c.CreatedAt, c.LastActivityAt, c.TurnCount, c.AllowedWebhookSources);

        public ConversationSummary ToSummary() => new(
            ConversationId, OwnerOid, Title, Status, CreatedAt, LastActivityAt, TurnCount, AllowedWebhookSources);
    }
}
