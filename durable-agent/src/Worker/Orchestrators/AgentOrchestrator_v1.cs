using System.Diagnostics.CodeAnalysis;
using DurableAgent.Contracts;
using DurableAgent.Worker.Activities;
using DurableAgent.Worker.Guards;
using Microsoft.DurableTask;
using Microsoft.DurableTask.Entities;

namespace DurableAgent.Worker.Orchestrators;

/// <summary>
/// The concrete, version-pinned agent orchestrator (spec §8.2). This <see cref="RunAsync"/> call
/// sequence is <b>frozen</b> once any instance is live — never reorder/insert/remove a
/// <c>CallActivity</c>/<c>WaitForExternalEvent</c>/<c>CreateTimer</c>. New behavior ships as
/// <c>AgentOrchestrator_v2</c> (D1). Fully deterministic: only <c>context.*</c> is used for time,
/// ids, timers, and I/O (§21.2).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores",
    Justification = "Orchestrator types are version-suffixed by design (spec §3.2/§8.1, D1).")]
public sealed class AgentOrchestrator_v1 : BaseOrchestrator
{
    /// <summary>Conversation TTL in days (deterministic constant; the TTL timer races the next message).</summary>
    public const int TtlDays = 14;

    /// <summary>Per-conversation turn cap (runaway guard, Appendix C / 13b).</summary>
    public const int MaxTurnsPerConversation = 200;

    /// <inheritdoc />
    public override async Task<object?> RunAsync(TaskOrchestrationContext context, AgentInput input)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        var stateId = StateId(input);

        while (true)
        {
            // TTL guard (C7): a 14-day timer races the next user message.
            var msgTask = context.WaitForExternalEvent<UserMessage>(EventNames.UserMessage, CancellationToken.None);
            var ttlTask = context.CreateTimer(context.CurrentUtcDateTime.AddDays(TtlDays), CancellationToken.None);
            if (await Task.WhenAny(msgTask, ttlTask) == ttlTask)
            {
                await context.Entities.CallEntityAsync(stateId, "MarkDormant", (CallEntityOptions?)null);
                return null; // autopurge reclaims the instance; digest retained for resume.
            }

            var msg = msgTask.Result;

            if (await context.Entities.CallEntityAsync<bool>(stateId, "IsDuplicate", msg.ClientMsgId, (CallEntityOptions?)null))
            {
                continue; // C2 / double-submit.
            }

            var idx = await context.Entities.CallEntityAsync<int>(stateId, "NextTurnIndex", (CallEntityOptions?)null);

            // Runaway guard (13b): stop a conversation that has run away past the turn cap.
            if (RunawayGuard.IsConversationExhausted(idx, MaxTurnsPerConversation))
            {
                context.SetCustomStatus(new { terminal = true, reason = "max-turns-exceeded" });
                break;
            }

            var turnId = $"turn-{input.ConversationId}-{idx}";
            var digest = await context.Entities.CallEntityAsync<ConversationDigest>(stateId, "GetDigest", (CallEntityOptions?)null);

            var req = BuildTurnRequest(input, turnId, msg.Text, digest);
            var turn = await context.CallActivityAsync<TurnResult>(ActivityNames.RunAgentTurn, req, StdRetry.Copilot);

            await CommitTurnAsync(context, input, stateId, turnId, idx, msg, turn);

            if (turn.NeedsApproval)
            {
                await HandleApprovalAsync(context, input, stateId, turn);
            }

            // v1: in-turn multi-agent is native (customAgents, §11.8); durable hand-off is v2 (§8.5).
            if (turn.FollowupAt is { } followupAt)
            {
                await context.CreateTimer(followupAt.UtcDateTime, CancellationToken.None);
            }

            if (turn.Terminal)
            {
                break;
            }
        }

        return null;
    }

    private static async Task CommitTurnAsync(
        TaskOrchestrationContext context, AgentInput input, EntityInstanceId stateId,
        string turnId, int idx, UserMessage msg, TurnResult turn)
    {
        context.SetCustomStatus(new { turnId, summary = turn.Summary, awaiting = "user" });

        var record = new TurnRecord(turnId, idx, msg.Text, turn.Summary, context.CurrentUtcDateTime, turn.Facts);
        await context.Entities.CallEntityAsync(stateId, "AppendTurn", record, (CallEntityOptions?)null);

        await context.CallActivityAsync(
            ActivityNames.PersistTranscript,
            new TranscriptArgs(input.ConversationId, input.OwnerOid, turnId, idx, msg, turn),
            StdRetry.ReadOnly);

        if (turn.CheckpointId is not null)
        {
            var mirror = new CheckpointMirror(turn.CheckpointId, turn.CheckpointTitle ?? "", turn.CheckpointSummary ?? "", context.CurrentUtcDateTime);
            await context.Entities.CallEntityAsync(stateId, "RecordCheckpoint", mirror, (CallEntityOptions?)null);
        }
    }

    private static async Task HandleApprovalAsync(
        TaskOrchestrationContext context, AgentInput input, EntityInstanceId stateId, TurnResult turn)
    {
        // Assign a replay-stable approval id + request time in the orchestrator (§3.1).
        var captured = turn.ApprovalRequest!;
        var ar = captured with
        {
            ApprovalId = "appr-" + context.NewGuid().ToString("N"),
            RequestedAt = context.CurrentUtcDateTime,
        };

        await context.CallActivityAsync(ActivityNames.NotifyApprover, new NotifyArgs(input.ConversationId, ar), StdRetry.Notify);
        context.SetCustomStatus(new { awaiting = "approval", approvalId = ar.ApprovalId });

        var slaTask = context.CreateTimer((ar.RequestedAt + ar.Sla).UtcDateTime, CancellationToken.None);
        var decisionTask = context.WaitForExternalEvent<ApprovalDecision>(EventNames.ApprovalPrefix + ar.ApprovalId, CancellationToken.None);
        if (await Task.WhenAny(decisionTask, slaTask) == slaTask)
        {
            return; // SLA elapsed → auto-handle (escalate/reject); loop resumes waiting for the user.
        }

        if (!decisionTask.Result.Approved)
        {
            await SeedFollowupTurnAsync(context, input, stateId, $"The requested action was rejected: {ar.Summary}.");
            return;
        }

        await context.CallActivityAsync<PayloadRef>(
            ActivityNames.ExecuteApprovedAction,
            new ExecuteApprovedArgs(ar.ToolName, ar.Args, $"ik-{ar.ApprovalId}-exec"),
            StdRetry.Mutating);

        // C0: re-enter the loop with a system-seeded turn so the model sees the action completed.
        await SeedFollowupTurnAsync(context, input, stateId, $"[approved-action-result] {ar.ToolName} completed.");
    }

    private static async Task SeedFollowupTurnAsync(
        TaskOrchestrationContext context, AgentInput input, EntityInstanceId stateId, string seedText)
    {
        var idx = await context.Entities.CallEntityAsync<int>(stateId, "NextTurnIndex", (CallEntityOptions?)null);
        var turnId = $"turn-{input.ConversationId}-{idx}";
        var digest = await context.Entities.CallEntityAsync<ConversationDigest>(stateId, "GetDigest", (CallEntityOptions?)null);

        var req = BuildTurnRequest(input, turnId, seedText, digest);
        var turn = await context.CallActivityAsync<TurnResult>(ActivityNames.RunAgentTurn, req, StdRetry.Copilot);

        var systemMsg = new UserMessage(seedText, $"sys-{turnId}", context.CurrentUtcDateTime);
        await CommitTurnAsync(context, input, stateId, turnId, idx, systemMsg, turn);
    }
}
