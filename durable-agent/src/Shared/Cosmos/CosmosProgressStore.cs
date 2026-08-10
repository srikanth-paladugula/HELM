using DurableAgent.Contracts;
using DurableAgent.Shared.Options;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Options;

namespace DurableAgent.Shared.Cosmos;

/// <summary>
/// <see cref="IProgressStore"/> over the Cosmos <c>progress</c> container via the shared client
/// (spec §13.2). The document id is <c>{turnId}-{seq}</c>, so appends are idempotent upserts; the
/// container carries a TTL so the activity trail auto-expires.
/// </summary>
public sealed class CosmosProgressStore : IProgressStore
{
    private readonly Container _container;

    /// <summary>Initializes the store.</summary>
    /// <param name="client">The shared Cosmos client.</param>
    /// <param name="options">Cosmos options carrying database/container names.</param>
    public CosmosProgressStore(CosmosClient client, IOptions<CosmosOptions> options)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        _container = client.GetContainer(options.Value.Database, options.Value.ProgressContainer);
    }

    /// <inheritdoc />
    public async Task AppendAsync(ProgressEvent progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(progress);
        await _container.UpsertItemAsync(progress, new PartitionKey(progress.ConversationId), cancellationToken: ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ProgressEvent>> ListAsync(string conversationId, long afterSeq, CancellationToken ct)
    {
        var query = new QueryDefinition("SELECT * FROM c WHERE c.conversationId = @cid AND c.seq > @after ORDER BY c.seq ASC")
            .WithParameter("@cid", conversationId)
            .WithParameter("@after", afterSeq);

        using FeedIterator<ProgressEvent> iterator = _container.GetItemQueryIterator<ProgressEvent>(
            query,
            requestOptions: new QueryRequestOptions { PartitionKey = new PartitionKey(conversationId) });

        var items = new List<ProgressEvent>();
        while (iterator.HasMoreResults)
        {
            FeedResponse<ProgressEvent> resp = await iterator.ReadNextAsync(ct).ConfigureAwait(false);
            items.AddRange(resp);
        }

        return items;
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
                await _container.DeleteItemAsync<ProgressEvent>(item.Id, new PartitionKey(conversationId), cancellationToken: ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Projection of just the Cosmos document id for bulk deletes.</summary>
    /// <param name="Id">The document id.</param>
    private sealed record IdOnly(string Id);
}
