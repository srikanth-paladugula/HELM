using DurableAgent.Contracts;
using Microsoft.DurableTask;

namespace DurableAgent.Worker.Activities;

/// <summary>
/// Thin <see cref="TaskActivity{TInput, TOutput}"/> wrappers that adapt the injectable activity
/// services to the Durable Task worker (spec §10). Registered under the names in
/// <c>ActivityNames</c>. Keeping the logic in the injectable services keeps it unit-testable.
/// </summary>
public sealed class RunAgentTurnActivity : TaskActivity<TurnRequest, TurnResult>
{
    private readonly RunAgentTurn _impl;

    /// <summary>Initializes the wrapper.</summary>
    /// <param name="impl">The activity implementation.</param>
    public RunAgentTurnActivity(RunAgentTurn impl) => _impl = impl;

    /// <inheritdoc />
    public override Task<TurnResult> RunAsync(TaskActivityContext context, TurnRequest input) =>
        _impl.ExecuteAsync(input, CancellationToken.None);
}

/// <summary>Registration wrapper for <see cref="PersistTranscript"/> (spec §10.8).</summary>
public sealed class PersistTranscriptActivity : TaskActivity<TranscriptArgs, object?>
{
    private readonly PersistTranscript _impl;

    /// <summary>Initializes the wrapper.</summary>
    /// <param name="impl">The activity implementation.</param>
    public PersistTranscriptActivity(PersistTranscript impl) => _impl = impl;

    /// <inheritdoc />
    public override async Task<object?> RunAsync(TaskActivityContext context, TranscriptArgs input)
    {
        await _impl.ExecuteAsync(input, CancellationToken.None);
        return null;
    }
}

/// <summary>Registration wrapper for <see cref="NotifyApprover"/> (spec §10.2).</summary>
public sealed class NotifyApproverActivity : TaskActivity<NotifyArgs, object?>
{
    private readonly NotifyApprover _impl;

    /// <summary>Initializes the wrapper.</summary>
    /// <param name="impl">The activity implementation.</param>
    public NotifyApproverActivity(NotifyApprover impl) => _impl = impl;

    /// <inheritdoc />
    public override async Task<object?> RunAsync(TaskActivityContext context, NotifyArgs input)
    {
        await _impl.ExecuteAsync(input, CancellationToken.None);
        return null;
    }
}

/// <summary>Registration wrapper for <see cref="ExecuteApprovedAction"/> (spec §10.3).</summary>
public sealed class ExecuteApprovedActionActivity : TaskActivity<ExecuteApprovedArgs, PayloadRef>
{
    private readonly ExecuteApprovedAction _impl;

    /// <summary>Initializes the wrapper.</summary>
    /// <param name="impl">The activity implementation.</param>
    public ExecuteApprovedActionActivity(ExecuteApprovedAction impl) => _impl = impl;

    /// <inheritdoc />
    public override Task<PayloadRef> RunAsync(TaskActivityContext context, ExecuteApprovedArgs input) =>
        _impl.ExecuteAsync(input, CancellationToken.None);
}
