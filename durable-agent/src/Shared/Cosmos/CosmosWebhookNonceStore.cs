using System.Net;
using System.Text.Json.Serialization;
using DurableAgent.Shared.Options;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Options;

namespace DurableAgent.Shared.Cosmos;

/// <summary>
/// <see cref="IWebhookNonceStore"/> backed by a Cosmos TTL container (spec §F3). Each nonce is a
/// document keyed by <c>{source}:{deliveryId}</c> with a Cosmos <c>ttl</c> property so the
/// platform expires records automatically. PK is <c>/source</c> to keep each source's nonces on
/// one logical partition.
/// </summary>
public sealed class CosmosWebhookNonceStore : IWebhookNonceStore
{
    private readonly Container _container;

    /// <summary>Initializes the store.</summary>
    /// <param name="client">The shared Cosmos client.</param>
    /// <param name="options">Cosmos options carrying the database and container names.</param>
    public CosmosWebhookNonceStore(CosmosClient client, IOptions<CosmosOptions> options)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        _container = client.GetContainer(options.Value.Database, options.Value.WebhookNoncesContainer);
    }

    /// <inheritdoc />
    public async Task<bool> TryRecordAsync(string source, string deliveryId, TimeSpan ttl, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(deliveryId);

        var doc = new NonceDoc(
            Id: $"{source}:{deliveryId}",
            Source: source,
            DeliveryId: deliveryId,
            Ttl: (int)Math.Ceiling(ttl.TotalSeconds));

        try
        {
            await _container.CreateItemAsync(doc, new PartitionKey(source), cancellationToken: ct)
                .ConfigureAwait(false);
            return true; // New — not a replay.
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
        {
            return false; // Already exists — replay detected.
        }
    }

    /// <summary>Cosmos document shape for a nonce entry.</summary>
    /// <param name="Id">Cosmos document id: <c>{source}:{deliveryId}</c>.</param>
    /// <param name="Source">Webhook source key (partition key).</param>
    /// <param name="DeliveryId">The provider-supplied delivery id.</param>
    /// <param name="Ttl">TTL in seconds; Cosmos deletes the document after this interval.</param>
    private sealed record NonceDoc(
        [property: JsonPropertyName("id")]    string Id,
        [property: JsonPropertyName("source")] string Source,
        [property: JsonPropertyName("deliveryId")] string DeliveryId,
        [property: JsonPropertyName("ttl")]   int Ttl);
}
