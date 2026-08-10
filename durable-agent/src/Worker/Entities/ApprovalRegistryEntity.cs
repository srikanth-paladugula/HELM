using DurableAgent.Contracts;
using Microsoft.DurableTask.Entities;

namespace DurableAgent.Worker.Entities;

/// <summary>
/// Multi-approver registry state for a single approval (spec §9.4). Tracks the required quorum and
/// received decisions; reports when quorum is first met so the caller raises a single
/// <c>approval-{id}</c> event.
/// </summary>
public sealed class ApprovalRegistryState
{
    /// <summary>Number of approvals required to reach quorum.</summary>
    public int Required { get; set; } = 1;

    /// <summary>The decisions received so far.</summary>
    public IList<ApprovalDecision> Received { get; } = new List<ApprovalDecision>();

    /// <summary>The recorded quorum-reaching decision, if any.</summary>
    public ApprovalDecision? Decision { get; set; }

    /// <summary>Sets the required quorum size.</summary>
    /// <param name="required">The number of approvals required.</param>
    public void SetRequired(int required) => Required = Math.Max(1, required);

    /// <summary>Records a decision and reports whether this call first reached quorum.</summary>
    /// <param name="decision">The approver's decision.</param>
    /// <returns><see langword="true"/> if this decision first reached quorum.</returns>
    public bool Record(ApprovalDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);
        Received.Add(decision);

        if (Decision is null && Received.Count >= Required)
        {
            Decision = decision;
            return true;
        }

        return false;
    }
}

/// <summary>Durable entity wrapper over <see cref="ApprovalRegistryState"/> (spec §9.4).</summary>
public sealed class ApprovalRegistryEntity : TaskEntity<ApprovalRegistryState>
{
    /// <inheritdoc />
    protected override ApprovalRegistryState InitializeState(TaskEntityOperation entityOperation) => new();

    /// <summary>Sets the required quorum size.</summary>
    /// <param name="required">The number of approvals required.</param>
    public void SetRequired(int required) => State.SetRequired(required);

    /// <summary>Records a decision and reports whether quorum was first reached.</summary>
    /// <param name="decision">The approver's decision.</param>
    /// <returns><see langword="true"/> if this decision first reached quorum.</returns>
    public bool Record(ApprovalDecision decision) => State.Record(decision);
}
