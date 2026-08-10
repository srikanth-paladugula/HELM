using DurableAgent.Contracts;
using DurableAgent.Shared.Options;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Options;

namespace DurableAgent.Shared.Cosmos;

/// <summary>
/// <see cref="ITranscriptStore"/> over the Cosmos <c>messages</c> container via Managed Identity
/// (spec §14.7). The document id is <c>{turnId}-{role}</c>, so appends are idempotent upserts (C2).
/// </summary>
public sealed class CosmosTranscriptStore : ITranscriptStore
{
    private readonly Container _container;

    /// <summary>Initializes the store.</summary>
    /// <param name="client">The shared Cosmos client.</param>
    /// <param name="options">Cosmos options carrying database/container names.</param>
    public CosmosTranscriptStore(CosmosClient client, IOptions<CosmosOptions> options)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        _container = client.GetContainer(options.Value.Database, options.Value.MessagesContainer);
    }

    /// <inheritdoc />
    public async Task AppendAsync(MessageRecord message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        await _container.UpsertItemAsync(message, new PartitionKey(message.ConversationId), cancellationToken: ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<Page<MessageRecord>> ReadAsync(string conversationId, string? cursor, int limit, CancellationToken ct)
    {
        var query = new QueryDefinition("SELECT * FROM c WHERE c.conversationId = @cid ORDER BY c.index ASC")
            .WithParameter("@cid", conversationId);

        using FeedIterator<MessageRecord> iterator = _container.GetItemQueryIterator<MessageRecord>(
            query,
            continuationToken: cursor,
            requestOptions: new QueryRequestOptions { PartitionKey = new PartitionKey(conversationId), MaxItemCount = limit });

        var items = new List<MessageRecord>();
        string? next = null;
        if (iterator.HasMoreResults)
        {
            FeedResponse<MessageRecord> resp = await iterator.ReadNextAsync(ct).ConfigureAwait(false);
            items.AddRange(resp);
            next = resp.ContinuationToken;
        }

        return new Page<MessageRecord>(items, next);
    }

    /// <inheritdoc />
    public async Task DeleteConversationAsync(string conversationId, CancellationToken ct)
    {
        var query = new QueryDefinition("SELECT c.id FROM c WHERE c.conversationId = @cid")
            .WithParameter("@cid", conversationId);

        using FeedIterator<IdOnly> iterator = _container.GetItemQueryIterator<IdOnly>(
            query,
            requestOptions: new QueryRequestOptions { PartitionKey = new PartitionKey(conversationId) });

        while (iterator.HasMoreResults)
        {
            FeedResponse<IdOnly> resp = await iterator.ReadNextAsync(ct).ConfigureAwait(false);
            foreach (var item in resp)
            {
                await _container.DeleteItemAsync<MessageRecord>(item.Id, new PartitionKey(conversationId), cancellationToken: ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Projection of just the Cosmos document id for bulk deletes.</summary>
    /// <param name="Id">The document id.</param>
    private sealed record IdOnly(string Id);
}
