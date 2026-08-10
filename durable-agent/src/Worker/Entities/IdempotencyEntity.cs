using DurableAgent.Contracts;
using Microsoft.DurableTask.Entities;

namespace DurableAgent.Worker.Entities;

/// <summary>The outcome of an idempotency <c>TryBegin</c> (spec §9.3).</summary>
public enum IdempotencyStatus
{
    /// <summary>The caller is the first to begin this key and should execute.</summary>
    Started,

    /// <summary>The action already completed; the stored result should be reused.</summary>
    AlreadyDone,
}

/// <summary>The result of <c>TryBegin</c>, carrying the stored result when already done (spec §9.3).</summary>
/// <param name="Status">Whether the action started or was already done.</param>
/// <param name="Result">The stored result payload when <see cref="IdempotencyStatus.AlreadyDone"/>.</param>
public sealed record IdempotencyResult(IdempotencyStatus Status, PayloadRef? Result);

/// <summary>
/// Idempotency state for a single key (spec §9.3). The entity instance id is the idempotency key,
/// so this state tracks one action: started, and (once complete) its stored result.
/// </summary>
public sealed class IdempotencyState
{
    /// <summary>Whether the action has begun.</summary>
    public bool Started { get; set; }

    /// <summary>Whether the action has completed.</summary>
    public bool Done { get; set; }

    /// <summary>The stored result payload once done.</summary>
    public PayloadRef? Result { get; set; }

    /// <summary>Begins the action, or reports that it already completed.</summary>
    /// <returns>The idempotency result.</returns>
    public IdempotencyResult TryBegin()
    {
        if (Done)
        {
            return new IdempotencyResult(IdempotencyStatus.AlreadyDone, Result);
        }

        Started = true;
        return new IdempotencyResult(IdempotencyStatus.Started, null);
    }

    /// <summary>Marks the action complete and stores its result.</summary>
    /// <param name="result">The result payload to store.</param>
    public void Complete(PayloadRef result)
    {
        Done = true;
        Result = result;
    }
}

/// <summary>Durable entity wrapper over <see cref="IdempotencyState"/> (spec §9.3).</summary>
public sealed class IdempotencyEntity : TaskEntity<IdempotencyState>
{
    /// <inheritdoc />
    protected override IdempotencyState InitializeState(TaskEntityOperation entityOperation) => new();

    /// <summary>Begins the keyed action, or returns the stored result if already done.</summary>
    /// <returns>The idempotency result.</returns>
    public IdempotencyResult TryBegin() => State.TryBegin();

    /// <summary>Marks the keyed action complete and stores its result.</summary>
    /// <param name="result">The result payload.</param>
    public void Complete(PayloadRef result) => State.Complete(result);
}
