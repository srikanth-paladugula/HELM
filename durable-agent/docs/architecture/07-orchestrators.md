---
title: Durable Orchestrators
description: Versioned orchestrators, the main conversation loop, determinism rules, the approval gate, and the versioning strategy.
author: Microsoft
ms.date: 2026-07-17
ms.topic: concept
keywords:
  - orchestrators
  - determinism
  - versioning
  - approval gate
  - durable task
estimated_reading_time: 14
---

## Purpose

Orchestrators in `src/Worker/Orchestrators` are the durable control flow for conversations. They call entities and activities, coordinate approvals, and park until the next user message or external event.

The fundamental constraint on orchestrators is **determinism**: the DTS runtime replays recorded history on every wake-up. Any non-deterministic code in an orchestrator will produce a different call sequence on replay and corrupt the instance.

## Files

| File | Purpose |
|---|---|
| `BaseOrchestrator.cs` | Abstract base — pure deterministic helpers only |
| `AgentOrchestrator_v1.cs` | The concrete v1 orchestrator — the frozen call sequence |
| `StdRetry.cs` | `TaskOptions` retry constants for each activity class |

## Determinism rules

The following are **never** allowed in orchestrator code. They are enforced in tests and flagged in code review.

| Forbidden | Replacement |
|---|---|
| `DateTime.UtcNow` | `ctx.CurrentUtcDateTime` |
| `Guid.NewGuid()` | `ctx.NewGuid()` |
| Any I/O (Key Vault, Blob, HTTP) | Delegate to an activity |
| `Task.Delay` | `ctx.CreateTimer` |
| `Environment.GetEnvironmentVariable` / config reads | Delegate to an activity |

Violating any of these causes replay to produce a different execution path than the recorded history, which terminates the instance with a non-determinism error.

## Versioning strategy

Running DTS instances replay their exact recorded history. If the call sequence changes (a new `CallActivity` or `WaitForExternalEvent` is inserted or removed), replay breaks for all existing instances.

The solution:

* Orchestrator types are version-suffixed: `AgentOrchestrator_v1`.
* `OrchestratorVersions.Current = "v1"` is the stamp used when starting new instances.
* The API starts `"AgentOrchestrator_" + Current` and stamps `AgentInput.PinnedVersion`.
* **The concrete call sequence (`RunAsync`, `HandleApproval`, `SeedFollowupTurn`) lives in the concrete type and is frozen once any instance is live.**
* New behavior ships as `AgentOrchestrator_v2 : BaseOrchestrator`. Only new conversations get `v2`. Both types remain registered until all `v1` instances drain via TTL.

```mermaid
graph LR
    New["New conversation"] --> V2["AgentOrchestrator_v2"]
    Old["Existing v1 instance"] --> V1["AgentOrchestrator_v1"]
    V1 -.->|TTL drain| Done["Terminated"]
```

## BaseOrchestrator

`BaseOrchestrator` is abstract and contains **only pure deterministic helpers** — no durable calls:

```csharp
public abstract class BaseOrchestrator : TaskOrchestrator<AgentInput, object?>
{
    protected static EntityInstanceId StateId(AgentInput i) => ...;
    protected static TurnRequest BuildTurnRequest(AgentInput i, string turnId, string prompt, ConversationDigest d) => ...;
    protected static PayloadRef PackInline(string s) => ...;
    protected static PayloadRef PackDigest(ConversationDigest d) => ...;
}
```

`StateId`, `BuildTurnRequest`, `PackInline`, `PackDigest` are pure computations. They never schedule a DTS operation. `RunAsync`, `HandleApproval`, and `SeedFollowupTurn` are in the concrete types because they schedule durable operations — placing them in the base would allow one edit to break every version's in-flight instances simultaneously.

## AgentOrchestrator_v1 main loop

```csharp
public override async Task<object?> RunAsync(TaskOrchestrationContext ctx, AgentInput input)
{
    var stateId = StateId(input);

    while (true)
    {
        // Race the next user message against a 14-day TTL timer.
        var msgTask = ctx.WaitForExternalEvent<UserMessage>("user-message");
        var ttlTask = ctx.CreateTimer(ctx.CurrentUtcDateTime.AddDays(14), CancellationToken.None);

        if (await Task.WhenAny(msgTask, ttlTask) == ttlTask)
        {
            await ctx.Entities.CallEntityAsync(stateId, "MarkDormant");
            return null; // instance terminates; digest retained for resume
        }

        var msg = msgTask.Result;

        // Deduplicate double-submitted messages.
        if (await ctx.Entities.CallEntityAsync<bool>(stateId, "IsDuplicate", msg.ClientMsgId))
            continue;

        var idx = await ctx.Entities.CallEntityAsync<int>(stateId, "NextTurnIndex");
        var turnId = $"turn-{input.ConversationId}-{idx}";
        var digest = await ctx.Entities.CallEntityAsync<ConversationDigest>(stateId, "GetDigest");

        var req = new TurnRequest(/* ... */ IdempotencyKey: $"ik-{turnId}-runturn");
        var turn = await ctx.CallActivityAsync<TurnResult>("RunAgentTurn", req, StdRetry.Copilot);

        ctx.SetCustomStatus(new { turnId, summary = turn.Summary, awaiting = "user" });

        await ctx.Entities.CallEntityAsync(stateId, "AppendTurn", /* ... */);
        await ctx.CallActivityAsync("PersistTranscript", /* ... */, StdRetry.ReadOnly);

        if (turn.CheckpointId is not null)
            await ctx.Entities.CallEntityAsync(stateId, "RecordCheckpoint", /* ... */);

        if (turn.NeedsApproval)       await HandleApproval(ctx, input, turn);
        if (turn.FollowupAt is { } at) await ctx.CreateTimer(at, CancellationToken.None);
        if (turn.Terminal)             break;
    }
    return null;
}
```

The `TTL` guard ensures every instance terminates within 14 days, which bounds how long old orchestrator versions must remain registered.

## Approval gate

When `RunAgentTurn` returns `NeedsApproval = true`, the turn has already ended — the `onPreToolUse` hook denied the high-impact tool and called `respondToPermission(deny)`, ending the Copilot session turn cleanly. The `ApprovalRequest` carries the exact `ToolName` and `Args` captured from the SDK `permission.requested` event.

```mermaid
sequenceDiagram
    participant Orch as Orchestrator
    participant NA as NotifyApprover
    participant Approver
    participant EA as ExecuteApprovedAction
    participant SFT as SeedFollowupTurn

    Orch->>NA: NotifyArgs(conversationId, ApprovalRequest)
    NA-->>Approver: Teams card / email with signed token
    Orch->>Orch: SetCustomStatus({ awaiting: "approval", approvalId })
    par SLA timer
        Orch->>Orch: CreateTimer(requestedAt + sla)
    and wait for decision
        Orch->>Orch: WaitForExternalEvent("approval-{id}")
    end
    alt Approved before SLA
        Approver->>API: POST /approvals/{id}
        API->>Orch: RaiseEvent("approval-{id}", ApprovalDecision)
        Orch->>EA: ExecArgs(toolName, args, idempotencyKey)
        EA-->>Orch: result string
        Orch->>SFT: seed text = "[approved-action-result] ..."
        SFT->>Orch: runs a full agent turn with seed as prompt
    else SLA expired / rejected
        Orch->>SFT: seed text = "The requested action was rejected..."
    end
```

`HandleApproval` parks with `WaitForExternalEvent` — a crash-durable wait that can last days. This is why the wait is in the orchestrator, not in the activity hook: a hook runs inside `RunAgentTurn` which has no orchestration context and would hit the 30-minute CLI session idle eviction.

**C0 — out-of-session execution.** `ExecuteApprovedAction` calls `IToolInvoker` directly, not through the Copilot CLI. The model only sees the result via `SeedFollowupTurn`, which runs a full new agent turn seeded with the action result. The model never sees DTS — it sees a follow-up prompt with the outcome.

## SeedFollowupTurn

`SeedFollowupTurn` runs the same activity sequence as a normal turn, but with a system-generated prompt instead of a user message. This re-enters the agent loop so the model can incorporate the approved-action result and produce the next reply.

```csharp
async Task SeedFollowupTurn(TaskOrchestrationContext ctx, AgentInput input, string seedText)
{
    var idx    = await ctx.Entities.CallEntityAsync<int>(stateId(input), "NextTurnIndex");
    var turnId = $"turn-{input.ConversationId}-{idx}";
    var digest = await ctx.Entities.CallEntityAsync<ConversationDigest>(stateId(input), "GetDigest");
    var req    = new TurnRequest(/* ... */ Prompt: PackInline(seedText), /* ... */);
    var turn   = await ctx.CallActivityAsync<TurnResult>("RunAgentTurn", req, StdRetry.Copilot);
    ctx.SetCustomStatus(new { turnId, summary = turn.Summary, awaiting = "user" });
    await ctx.Entities.CallEntityAsync(stateId(input), "AppendTurn", /* ... */);
    await ctx.CallActivityAsync("PersistTranscript", /* ... */, StdRetry.ReadOnly);
}
```

## StdRetry

```csharp
public static class StdRetry
{
    public static TaskOptions Copilot    = /* 3 attempts, 3s → ×2 → 30s */;
    public static TaskOptions ReadOnly   = /* 5 attempts, 2s → ×2 → 60s */;
    public static TaskOptions Mutating   = /* 3 attempts, 5s → ×2 → 60s */;
    public static TaskOptions Notify     = /* 5 attempts, 5s → ×2 */;
}
```

These are the DTS-level (durable backstop) retry parameters. Transport-level resilience inside each activity is separate — it covers a single HTTP call within one attempt.

## Instance lifecycle

```mermaid
stateDiagram-v2
    [*] --> Running : POST /conversations
    Running --> WaitingForMessage : turn complete, park
    WaitingForMessage --> Running : RaiseEvent("user-message")
    WaitingForMessage --> Dormant : TTL timer fires
    Running --> WaitingForApproval : NeedsApproval = true
    WaitingForApproval --> Running : RaiseEvent("approval-{id}") approved
    WaitingForApproval --> Running : SLA expired → seed rejection turn
    Running --> Terminated : Terminal = true
    Dormant --> [*] : autopurge after retention window
    Terminated --> [*]
```

## Security aspects

* **No I/O in orchestrators.** The determinism constraint means orchestrators cannot read from Key Vault, HTTP, or any live source — only deterministic computations and durable calls. This eliminates an entire class of potential secret leakage paths.
* **`SetCustomStatus` carries only metadata.** The custom status written to DTS contains `turnId`, `summary`, and `awaiting` — never tool bodies, never the assistant response text, never the GitHub token. This is what operators see in the DTS dashboard.
* **`ctx.NewGuid()` for `approvalId`.** Replay-stable GUID generation means the approval ID is the same on every replay, preventing phantom event orphans.
* **Versioning prevents silent behavior change.** A new version ships as a new type. There is no "upgrade existing instance" path — existing instances run to completion on the version they started with.
* **TTL bounds retention.** All instances terminate within 14 days, limiting how long conversation state is held in DTS.

## See also

* [Entities](05-entities.md) — `ConversationStateEntity`, `IdempotencyEntity`
* [Activities](06-activities.md) — `RunAgentTurn`, `NotifyApprover`, `ExecuteApprovedAction`, `PersistTranscript`
* [Sequence flows](flows.md) — full turn and approval walk-throughs
