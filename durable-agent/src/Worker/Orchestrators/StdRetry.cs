using Microsoft.DurableTask;
using DurableAgent.Worker.Activities;

namespace DurableAgent.Worker.Orchestrators;

/// <summary>
/// Activity-level durable retry policies (spec §3.5). These are the DTS durable backstop; a single
/// outbound HTTP call inside an activity is separately wrapped by the standard resilience handler
/// (§14.4). Keep transport retries short so DTS owns the long-horizon retry.
/// </summary>
public static class StdRetry
{
    /// <summary>Copilot turn: 3 attempts, 3s → ×2 → 30s cap.</summary>
    public static TaskOptions Copilot { get; } = Build(3, 3, 30);

    /// <summary>Read-only (token fetch, blob read, transcript): 5 attempts, 2s → ×2 → 60s cap.</summary>
    public static TaskOptions ReadOnly { get; } = Build(5, 2, 60);

    /// <summary>Mutating (approved action): 3 attempts, 5s → ×2 → 60s cap; must be idempotent.</summary>
    public static TaskOptions Mutating { get; } = Build(3, 5, 60);

    /// <summary>Notify: 5 attempts, 5s → ×2 → 60s cap; at-least-once delivery acceptable.</summary>
    public static TaskOptions Notify { get; } = Build(5, 5, 60);

    private static TaskOptions Build(int attempts, int firstSeconds, int maxSeconds) =>
        new(new RetryPolicy(
            maxNumberOfAttempts: attempts,
            firstRetryInterval: TimeSpan.FromSeconds(firstSeconds),
            backoffCoefficient: 2.0,
            maxRetryInterval: TimeSpan.FromSeconds(maxSeconds),
            retryTimeout: null));
}

/// <summary>
/// Durable Task activity names (spec §10). Bound to the registration wrapper type names via
/// <c>nameof</c> so the orchestrator's <c>CallActivityAsync</c> names always match
/// <c>AddActivity&lt;TWrapper&gt;()</c> registration (which uses the type name).
/// </summary>
public static class ActivityNames
{
    /// <summary>The only Copilot caller (§10.1).</summary>
    public const string RunAgentTurn = nameof(RunAgentTurnActivity);

    /// <summary>Approver notification (§10.2).</summary>
    public const string NotifyApprover = nameof(NotifyApproverActivity);

    /// <summary>Out-of-session approved tool execution (§10.3).</summary>
    public const string ExecuteApprovedAction = nameof(ExecuteApprovedActionActivity);

    /// <summary>Idempotent transcript persistence (§10.8).</summary>
    public const string PersistTranscript = nameof(PersistTranscriptActivity);
}

/// <summary>Durable Task external event names (spec §5, §8).</summary>
public static class EventNames
{
    /// <summary>A user message delivered into the conversation.</summary>
    public const string UserMessage = "user-message";

    /// <summary>Prefix for an approval decision event (<c>approval-{approvalId}</c>).</summary>
    public const string ApprovalPrefix = "approval-";
}
