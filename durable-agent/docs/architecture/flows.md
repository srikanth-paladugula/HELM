---
title: Sequence Flows
description: End-to-end walkthroughs of a normal turn, an approval gate, and a conversation resume from a dormant state.
author: Microsoft
ms.date: 2026-07-17
ms.topic: concept
keywords:
  - sequence flows
  - turn flow
  - approval flow
  - conversation resume
estimated_reading_time: 8
---

## Normal turn (no approval)

```mermaid
sequenceDiagram
    participant Client
    participant API
    participant DTS
    participant Orch as AgentOrchestrator_v1
    participant State as ConversationStateEntity
    participant RT as RunAgentTurn
    participant IdempEnt as IdempotencyEntity
    participant TokenBroker as ITokenBroker
    participant PayloadStore as IPayloadStore
    participant CLI as Copilot CLI
    participant WPS as Web PubSub
    participant PT as PersistTranscript
    participant Transcript as ITranscriptStore
    participant ConvStore as IConversationStore
    participant OTel as App Insights

    Client->>API: POST /chat conversationId + message + clientMsgId
    API->>API: Validate JWT + ownership
    API->>DTS: RaiseEvent user-message
    API-->>Client: 202

    DTS->>Orch: resume on event
    Orch->>State: IsDuplicate clientMsgId
    State-->>Orch: false
    Orch->>State: NextTurnIndex
    State-->>Orch: 4
    Orch->>State: GetDigest
    State-->>Orch: ConversationDigest
    Orch->>RT: TurnRequest oid + turnId + prompt + digest + idempotencyKey

    RT->>IdempEnt: TryBegin ik-turn-4-runturn
    IdempEnt-->>RT: Started
    RT->>TokenBroker: GetUsableTokenAsync oid
    TokenBroker-->>RT: token
    RT->>PayloadStore: Unpack prompt and digest
    RT->>CLI: Resume session or Create with customAgents + hooks + prime from digest

    loop model generating
        CLI-->>WPS: assistant.message_delta
        WPS-->>Client: token stream
    end

    CLI-->>RT: full response on session.idle
    RT->>RT: ParseTurnEnvelope - directives + facts + checkpointSummary
    RT->>OTel: ToolInvocation + TurnTelemetry
    RT->>IdempEnt: Complete ik-turn-4-runturn
    RT-->>Orch: TurnResult

    Orch->>DTS: SetCustomStatus turnId + summary + awaiting user
    Orch->>State: AppendTurn turnId + index + msg + facts
    Note over Orch,State: RecordCheckpoint called here only if SDK compacted this turn

    Orch->>PT: TranscriptArgs conversationId + ownerOid + turnId + index + UserMessage + TurnResult
    PT->>Transcript: AppendAsync Id=turnId-user Role=user Body=userText
    Transcript-->>PT: upserted - idempotent on Id
    PT->>Transcript: AppendAsync Id=turnId-assistant Role=assistant Body=assistantText
    Transcript-->>PT: upserted - idempotent on Id
    PT->>ConvStore: UpsertAsync lastActivityAt + turnCount + title if first turn
    ConvStore-->>PT: updated

    Orch->>Orch: WaitForExternalEvent user-message
```

The API returns 202 before the turn completes. The client receives the response token-by-token via Web PubSub and can also read the final answer from `GET /conversations/{id}/messages` after the turn completes.

## Approval gate

```mermaid
sequenceDiagram
    participant Client
    participant API
    participant Orch
    participant RT as RunAgentTurn
    participant CLI
    participant NA as NotifyApprover
    participant Approver
    participant EA as ExecuteApprovedAction
    participant SFT as SeedFollowupTurn

    Note over RT,CLI: onPreToolUse fires for a high-impact tool
    CLI->>RT: permission.requested toolCallId + toolName + args
    RT->>CLI: respondToPermission deny
    CLI-->>RT: Turn ends on session.idle
    RT-->>Orch: TurnResult NeedsApproval=true + ApprovalRequest

    Orch->>NA: NotifyArgs conversationId + ApprovalRequest
    NA->>Approver: Teams card / email with signed approval token
    Orch->>DTS: SetCustomStatus awaiting approval + approvalId
    Orch->>Orch: WaitForExternalEvent approval-id races SLA timer

    Approver->>API: POST /approvals/id approved=true
    API->>API: Decode + verify HMAC token, check approverOid
    API->>DTS: RaiseEvent approval-id + ApprovalDecision

    Orch->>EA: ExecArgs toolName + args + idempotencyKey
    EA->>IToolInvoker: InvokeAsync toolName + args + idempotencyKey
    IToolInvoker->>MCPServer: HTTP + Idempotency-Key header
    MCPServer-->>IToolInvoker: result
    EA-->>Orch: result string

    Orch->>SFT: seedText approved-action-result
    Note over SFT: Runs a full RunAgentTurn with seed as prompt
    SFT-->>Orch: TurnResult model response with result incorporated
    Orch->>DTS: SetCustomStatus awaiting user
```

The key sequence:

1. The tool is **denied in-session** — the turn ends cleanly with the hook capturing the exact tool call.
2. The orchestrator parks on a **durable wait** — can last days; survives restarts.
3. After approval, `ExecuteApprovedAction` runs the tool **out-of-session** via `IToolInvoker`.
4. `SeedFollowupTurn` re-enters the agent loop so the model sees the result and continues.

The model never sees DTS. DTS never executes a tool call through the Copilot session.

## Conversation resume from dormant state

```mermaid
sequenceDiagram
    participant Client
    participant API
    participant DTS
    participant Orch as AgentOrchestrator_v1 new instance
    participant State as ConversationStateEntity

    Note over State: Prior instance TTL-expired, MarkDormant called
    Client->>API: POST /chat conversationId + message
    API->>DTS: GetInstanceAsync conversationId
    DTS-->>API: Completed - expired
    API->>API: Resume path - new instance, same conversationId
    API->>DTS: ScheduleNewOrchestrationInstanceAsync AgentInput + ResumeChainId
    API->>DTS: RaiseEvent user-message
    API-->>Client: 202

    DTS->>Orch: start
    Orch->>State: IsDuplicate
    State-->>Orch: false
    Orch->>State: NextTurnIndex - continues from prior index
    Orch->>State: GetDigest
    State-->>Orch: ConversationDigest still present, not purged
    Note over Orch: RunAgentTurn primes the new CLI session from the digest
    Note over Orch: Conversation continues as if uninterrupted
```

The client uses the same `conversationId` — there is no "start a new conversation" step. The resume is transparent. The entity's digest bridges the gap between the old and new instance.

## Compaction event in a turn

```mermaid
sequenceDiagram
    participant CLI
    participant Listen as CopilotTelemetryListener
    participant RT as RunAgentTurn
    participant Orch
    participant State as ConversationStateEntity

    Note over CLI: Context reaches ~80% of window
    CLI->>Listen: session.compaction_start
    CLI->>CLI: Write checkpoint file to workspace
    CLI->>Listen: session.compaction_complete checkpointId + title
    Listen->>RT: CompactionThisTurn = true
    RT->>RT: Read checkpoint file from workspace checkpoints folder
    RT-->>Orch: TurnResult CheckpointId + CheckpointTitle + CheckpointSummary
    Orch->>State: RecordCheckpoint CheckpointMirror
    Note over State: Replaces prior checkpoint, entity stays small
```

Compaction happens at most once per ~80% threshold. Most turns produce no compaction event. Between checkpoints, `RecentTurns` from `AppendTurn` carry the delta.

## See also

* [Orchestrators](07-orchestrators.md) — detailed call sequence and approval gate code
* [Activities](06-activities.md) — step-by-step `RunAgentTurn` execution
* [Entities](05-entities.md) — what `AppendTurn` and `RecordCheckpoint` store
* [Copilot](08-copilot.md) — session hooks and compaction
