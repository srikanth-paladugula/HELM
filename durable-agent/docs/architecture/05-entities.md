---
title: Durable Entities
description: The four durable entities that hold conversation state, token leases, idempotency records, and approval coordination.
author: Microsoft
ms.date: 2026-07-17
ms.topic: concept
keywords:
  - durable entities
  - conversation state
  - idempotency
  - token lease
  - approval registry
estimated_reading_time: 10
---

## Purpose

Durable entities in `src/Worker/Entities` are the stateful components of the outer loop. They survive restarts, are single-threaded by key, and are called by activities and orchestrators through the DTS entity protocol.

Four entities handle distinct concerns. None of them run I/O — that is the activity's job.

## ConversationStateEntity

**Key:** `conversationId`

This entity is the rehydration model for a conversation. It stores a bounded, structured summary — not a full transcript. The complete verbatim transcript lives in Cosmos DB (the display model).

### State shape

```csharp
{
    List<TurnRecord> Turns;               // trimmed to last N turns
    List<MemoryFact> Facts;               // accumulates; survives compaction
    CheckpointMirror? Checkpoint;         // the latest SDK compaction summary
    BoundedSet<string> SeenClientMsgIds;  // ring of last ~200 client message IDs
    int NextIndex;                        // monotonic turn counter
    bool Dormant;                         // set when the TTL timer fires
    string? ResumeChainId;               // links a resumed conversation to the original
}
```

### Operations

| Operation | Behavior |
|---|---|
| `NextTurnIndex()` | Returns and increments `NextIndex`. Used by the orchestrator to assign `turnId`. |
| `IsDuplicate(clientMsgId)` | Returns `true` if the ID is in `SeenClientMsgIds`; otherwise adds it and returns `false`. Prevents double-submitted messages from producing duplicate turns. |
| `GetDigest()` | Returns a `ConversationDigest`: the latest `Checkpoint` + full `Facts` + the last few `TurnRecord`s. Used only when priming an evicted CLI session. |
| `AppendTurn(args)` | Adds a `TurnRecord` (verbatim user + assistant text, turn ID, index, timestamp). Merges the turn's `MemoryFact`s into the entity-wide `Facts` list. Trims `Turns` to stay under the state size limit. |
| `RecordCheckpoint(mirror)` | Replaces the single `Checkpoint` with the latest `CheckpointMirror`. Called only when the SDK actually compacted this turn. |
| `MarkDormant()` | Sets `Dormant = true`. Called when the TTL timer fires. The digest is retained for a potential resume. |

### What AppendTurn stores vs what RecordCheckpoint stores

These two writes are complementary:

| | `AppendTurn` | `RecordCheckpoint` |
|---|---|---|
| Stores | `TurnRecord` (verbatim text) + merges `MemoryFact`s | One `CheckpointMirror` (SDK's compacted prose summary) |
| Origin | Activity — exact text + extracted facts | Activity — SDK checkpoint file from CLI workspace |
| Cardinality | Appends (old turns trimmed) | Replaces (latest only) |
| Fidelity | Exact recent turns + precise typed facts | Broad lossy summary |
| Used in rehydration | `[Facts]` block + `[Recent]` block | `[Checkpoint]` block |

Example of what these look like in practice:

**CheckpointMirror** (from `RecordCheckpoint`):
```json
{
  "checkpointId": "ckpt-7f3a",
  "sdkSummary": "User asked to summarize open Sev-2 Payments incidents and draft a status note. Three open incidents found: INC-4471, INC-4472, INC-4473. Draft created. Awaiting next instruction.",
  "at": "2026-06-17T12:00:04Z"
}
```

**TurnRecord** (from `AppendTurn`):
```json
{
  "turnId": "turn-conv-8842a1-1",
  "index": 1,
  "userText": "Summarize the open Sev-2 incidents for Payments and draft a status note",
  "assistantText": "Found 3 open Sev-2 incidents for Payments...",
  "factsExtracted": [
    { "kind": "entity",     "key": "service",        "value": "Payments" },
    { "kind": "entity",     "key": "incident",       "value": "INC-4471 gateway timeouts" },
    { "kind": "resourceId", "key": "draftMessageId", "value": "AAMkAGI2..." },
    { "kind": "openTask",   "key": "followup",       "value": "send the draft after user confirms" }
  ]
}
```

The checkpoint captures "what happened broadly"; the facts capture "what exact values matter" — resource IDs, incident numbers, draft handles. A prose summary would blur these.

### State size constraint

The entity's serialized state must stay under `Entity__MaxStateBytes` (default 800 KB). `AppendTurn` trims `Turns` to enforce this. The entity never stores tool response bodies — those are audit-only in the observability store.

## TokenLeaseEntity

**Key:** `oid` (one entity per user)

Serializes GitHub token refresh across concurrent turns for the same user.

| Operation | Behavior |
|---|---|
| `Acquire()` | Returns `true` if the lease is free and marks it held. Returns `false` if already held. |
| `Release()` | Releases the lease. Auto-expires a stale lease after 60 seconds to prevent deadlock if the activity crashes holding it. |

`ITokenBroker.GetUsableTokenAsync` (in `Shared`) acquires this lease before attempting a refresh. The double-check inside the lease (re-read expiry after acquiring) means only one concurrent refresh completes; the others return the token written by the winner.

## IdempotencyEntity

**Key:** `idempotencyKey` (one entity per action)

Every mutating activity and `RunAgentTurn` use this entity to guarantee exactly-once execution on retry.

| Operation | Behavior |
|---|---|
| `TryBegin(key)` | Returns `Started` if the key is new, or `AlreadyDone(resultRef)` if the action already completed. |
| `Complete(key, resultRef)` | Records the result. Future `TryBegin` calls return `AlreadyDone`. Large results stored as a `PayloadRef`. |

If an activity crashes after completing its side-effect but before returning, DTS retries it. `TryBegin` returns `AlreadyDone` on the retry and the activity returns the original result without re-executing the side-effect.

Replay-stable keys like `ik-{turnId}-runturn` or `ik-{approvalId}-exec` are computed deterministically in the orchestrator using `ctx.NewGuid()` or values already in scope — no `Guid.NewGuid()` calls.

## ApprovalRegistryEntity

**Key:** `approvalId`

Tracks multi-approver quorum for an approval request.

```csharp
{ Required: int, Received: List<ApprovalDecision>, Decision: ApprovalDecision? }
```

When the received count reaches quorum, the entity raises the `approval-{approvalId}` event on the orchestration. The orchestrator's `WaitForExternalEvent` call unblocks.

This entity is optional for the single-approver case — the orchestrator can `WaitForExternalEvent` directly. The entity becomes useful when two or more approvers must agree before an action proceeds.

## Entity interaction in a turn

```mermaid
sequenceDiagram
    participant Orch as AgentOrchestrator_v1
    participant State as ConversationStateEntity
    participant Idem as IdempotencyEntity
    participant Token as TokenLeaseEntity

    Orch->>State: IsDuplicate(clientMsgId)
    State-->>Orch: false (not seen)
    Orch->>State: NextTurnIndex()
    State-->>Orch: 4
    Orch->>State: GetDigest()
    State-->>Orch: ConversationDigest
    Note over Orch: CallActivity RunAgentTurn
    Note over Idem: TryBegin(ik-turn-4-runturn)
    Note over Token: Acquire() → refresh if needed
    Note over Token: Release()
    Note over Idem: Complete(ik-turn-4-runturn, result)
    Orch->>State: AppendTurn(turnId, index, msg, result)
    Orch->>State: RecordCheckpoint(mirror)  [if SDK compacted this turn]
```

## Security aspects

* **Entity state never contains tokens or secrets.** Only `oid` (non-PII) crosses DTS boundaries. The token lives in activity-local memory.
* **Tool response bodies never enter entity state.** The `AppendTurn` operation stores only `TurnRecord.UserText` and `TurnRecord.AssistantText`. Tool calls are audit-only in the observability store.
* **Bounded `SeenClientMsgIds`.** The deduplication ring is capped at ~200 entries to prevent unbounded state growth. Old entries fall off naturally.
* **`IdempotencyEntity` prevents double side-effects.** Every mutating external call is gated, including the out-of-session `ExecuteApprovedAction`. This is the primary guard against retried activities causing duplicate mutations.
* **`TokenLeaseEntity` auto-expires.** A 60-second automatic expiry prevents a crash while holding the lease from blocking all subsequent refreshes for that user.

## See also

* [Orchestrators](07-orchestrators.md) — calls entities at each turn step
* [Activities](06-activities.md) — `RunAgentTurn` reads the digest; `PersistTranscript` updates Cosmos (not the entity)
* [Copilot](08-copilot.md) — session manager uses the digest returned by `GetDigest`
