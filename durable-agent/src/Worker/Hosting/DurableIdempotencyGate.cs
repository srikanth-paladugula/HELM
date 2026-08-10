using DurableAgent.Contracts;
using DurableAgent.Worker.Activities;
using DurableAgent.Worker.Entities;
using Microsoft.DurableTask.Client;
using Microsoft.DurableTask.Client.Entities;
using Microsoft.DurableTask.Entities;

namespace DurableAgent.Worker.Hosting;

/// <summary>
/// The real <see cref="IIdempotencyGate"/> (spec §9.3), backed by the <see cref="IdempotencyEntity"/>
/// reached through the Durable Task client. <c>TryBegin</c> reads the entity's current state to decide
/// whether the keyed action already completed; a first begin signals the entity to mark it started.
/// <c>Complete</c> signals the entity with the stored result. Entity signals are one-way, so the read
/// in <c>TryBegin</c> provides the returned status (the durable retry that re-enters this gate observes
/// the completed state written by the prior attempt).
/// </summary>
public sealed class DurableIdempotencyGate : IIdempotencyGate
{
    private readonly DurableTaskClient _client;

    /// <summary>Initializes the gate.</summary>
    /// <param name="client">The Durable Task client used to reach the entity.</param>
    public DurableIdempotencyGate(DurableTaskClient client) =>
        _client = client ?? throw new ArgumentNullException(nameof(client));

    private static EntityInstanceId IdFor(string idempotencyKey) => new(nameof(IdempotencyEntity), idempotencyKey);

    /// <inheritdoc />
    public async Task<IdempotencyResult> TryBeginAsync(string idempotencyKey, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        var id = IdFor(idempotencyKey);

        var metadata = await _client.Entities.GetEntityAsync<IdempotencyState>(id, cancellation: ct).ConfigureAwait(false);
        if (metadata?.State is { Done: true } state)
        {
            return new IdempotencyResult(IdempotencyStatus.AlreadyDone, state.Result);
        }

        await _client.Entities.SignalEntityAsync(id, nameof(IdempotencyEntity.TryBegin), cancellation: ct).ConfigureAwait(false);
        return new IdempotencyResult(IdempotencyStatus.Started, null);
    }

    /// <inheritdoc />
    public async Task CompleteAsync(string idempotencyKey, PayloadRef result, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        ArgumentNullException.ThrowIfNull(result);
        await _client.Entities
            .SignalEntityAsync(IdFor(idempotencyKey), nameof(IdempotencyEntity.Complete), result, cancellation: ct)
            .ConfigureAwait(false);
    }
}
