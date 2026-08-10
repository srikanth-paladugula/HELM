using DurableAgent.Shared.Tokens;
using DurableAgent.Worker.Entities;
using Microsoft.DurableTask.Client;
using Microsoft.DurableTask.Client.Entities;
using Microsoft.DurableTask.Entities;

namespace DurableAgent.Worker.Hosting;

/// <summary>
/// The real <see cref="ITokenLeaseGate"/> (spec §9.2), backed by the <see cref="TokenLeaseEntity"/>
/// reached through the Durable Task client. Serializes per-<c>oid</c> GitHub token refresh. Entity
/// signals are one-way, so acquisition is confirmed by reading the entity's <c>Held</c> state after
/// signaling <c>Acquire</c>; the entity's stale-lease TTL guarantees a crashed holder cannot block
/// refresh forever.
/// </summary>
public sealed class DurableTokenLeaseGate : ITokenLeaseGate
{
    private readonly DurableTaskClient _client;

    /// <summary>Initializes the gate.</summary>
    /// <param name="client">The Durable Task client used to reach the entity.</param>
    public DurableTokenLeaseGate(DurableTaskClient client) =>
        _client = client ?? throw new ArgumentNullException(nameof(client));

    private static EntityInstanceId IdFor(string oid) => new(nameof(TokenLeaseEntity), oid);

    /// <inheritdoc />
    public async Task<bool> TryAcquireAsync(string oid, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(oid);
        var id = IdFor(oid);

        await _client.Entities.SignalEntityAsync(id, nameof(TokenLeaseEntity.Acquire), cancellation: ct).ConfigureAwait(false);

        var metadata = await _client.Entities.GetEntityAsync<TokenLeaseState>(id, cancellation: ct).ConfigureAwait(false);
        return metadata?.State is { Held: true };
    }

    /// <inheritdoc />
    public async Task ReleaseAsync(string oid, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(oid);
        await _client.Entities
            .SignalEntityAsync(IdFor(oid), nameof(TokenLeaseEntity.Release), cancellation: ct)
            .ConfigureAwait(false);
    }
}
