using System.Net;
using System.Text.Json.Serialization;
using DurableAgent.Shared.Options;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Options;

namespace DurableAgent.Shared.Cosmos;

/// <summary>
/// <see cref="IMessageDeduplicationStore"/> backed by a Cosmos TTL container (spec §F6). Documents
/// are keyed by <c>{conversationId}:{clientMsgId}</c> with a Cosmos <c>ttl</c> property that
/// matches the conversation TTL so they expire automatically. PK is <c>/conversationId</c>.
/// </summary>
public sealed class CosmosMessageDeduplicationStore : IMessageDeduplicationStore
{
    private readonly Container _container;

    /// <summary>Initializes the store.</summary>
    /// <param name="client">The shared Cosmos client.</param>
    /// <param name="options">Cosmos options carrying the database and container names.</param>
    public CosmosMessageDeduplicationStore(CosmosClient client, IOptions<CosmosOptions> options)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        _container = client.GetContainer(options.Value.Database, options.Value.DedupContainer);
    }

    /// <inheritdoc />
    public async Task<bool> IsDuplicateAsync(string conversationId, string clientMsgId, TimeSpan ttl, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(conversationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientMsgId);

        var doc = new DedupDoc(
            Id: $"{conversationId}:{clientMsgId}",
            ConversationId: conversationId,
            ClientMsgId: clientMsgId,
            Ttl: (int)Math.Ceiling(ttl.TotalSeconds));

        try
        {
            await _container.CreateItemAsync(doc, new PartitionKey(conversationId), cancellationToken: ct)
                .ConfigureAwait(false);
            return false; // New — not a replay.
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
        {
            return true; // Already exists — duplicate.
        }
    }

    /// <summary>Cosmos document shape for a dedup entry.</summary>
    /// <param name="Id">Cosmos document id: <c>{conversationId}:{clientMsgId}</c>.</param>
    /// <param name="ConversationId">The conversation id (partition key).</param>
    /// <param name="ClientMsgId">The client-supplied message id.</param>
    /// <param name="Ttl">TTL in seconds; Cosmos deletes the document after this interval.</param>
    private sealed record DedupDoc(
        [property: JsonPropertyName("id")]             string Id,
        [property: JsonPropertyName("conversationId")] string ConversationId,
        [property: JsonPropertyName("clientMsgId")]    string ClientMsgId,
        [property: JsonPropertyName("ttl")]            int Ttl);
}
