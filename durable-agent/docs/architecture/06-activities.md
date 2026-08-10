---
title: Activities Layer
description: All I/O in the durable agent — RunAgentTurn, approvals, transcript persistence, tool invocation, and telemetry emission.
author: Microsoft
ms.date: 2026-07-17
ms.topic: concept
keywords:
  - activities
  - runagentTurn
  - tool invoker
  - transcript
  - telemetry
estimated_reading_time: 12
---

## Purpose

Activities in `src/Worker/Activities` are the only places in the system that perform I/O. Orchestrators are deterministic and call activities; activities call the outside world.

Each activity has well-defined retry behavior (from `StdRetry`) and, where it produces a side-effect, is gated by `IdempotencyEntity`.

## Activity retry classes

| Class | Max attempts | Backoff | Notes |
|---|---|---|---|
| Read-only | 5 | 2 s → ×2 → 60 s cap | Transient failures only |
| Copilot turn | 3 | 3 s → ×2 → 30 s | 401 triggers a refresh sub-step, not a blind retry |
| Mutating | 3 | 5 s → ×2 → 60 s | **Must** be idempotent — gated by `IdempotencyEntity` |
| Notify | 5 | 5 s → ×2 | At-least-once delivery acceptable |

## RunAgentTurn

This is the only activity that calls the Copilot CLI. Everything else in the system that might seem like "calling the model" ultimately goes through here.

```
In:  TurnRequest
Out: TurnResult
```

Execution steps:

```mermaid
flowchart TD
    A["1. IdempotencyEntity.TryBegin(key)<br/>If AlreadyDone - return stored result"] --> B
    B["2. ITokenBroker.GetUsableTokenAsync(oid)"] --> C
    C["3. IPayloadStore.Unpack(prompt, digest)"] --> D
    D["4. ICopilotClientFactory.For(conversationId)<br/>mode:empty - no ambient user"] --> E
    E["5. Configure TelemetryConfig + CompactionPolicy<br/>Attach CopilotTelemetryListener<br/>Subscribe to compaction events"] --> F
    F["5a. Register session hooks:<br/>onPreToolUse - allow-list + deny high-impact<br/>onPostToolUse - redact + audit blob<br/>onUserPromptSubmitted - input guards"] --> G
    G["6. Resume session or Create with customAgents, hooks, streaming<br/>Prime from digest via onSessionStart.additionalContext"] --> H
    H["7. Subscribe assistant.message_delta - publish to Web PubSub"] --> I
    I["8. session.SendAndWaitAsync(prompt)"] --> J
    J["9. ParseTurnEnvelope(response)<br/>Extract: directives, facts, checkpointSummary"] --> K
    K["10. Emit ToolInvocation + TurnTelemetry to observability store<br/>Tool bodies - audit Blob if large"] --> L
    L["12. Pack TurnResult: AssistantText + directives + facts + checkpoint fields"] --> M
    M["13. IdempotencyEntity.Complete(key, result)"] --> N["14. Return TurnResult"]
```

Step 8 is where the inner agent loop runs. Everything before it is setup; everything after it is wrapping the result.

**The invariant hold point:** the activity calls the Copilot CLI. The Copilot CLI calls the model. The model calls tools. None of this is visible to DTS — DTS only sees the activity's input and output. DTS never dispatches a tool call.

**On GitHub 401 during step 8:** refresh once via `ITokenBroker`, retry `SendAndWaitAsync` in the same attempt. If still 401, return a terminal `TurnResult` with a re-link message.

**Session priming (step 6):** if the session is new (evicted or first time), `onSessionStart` fires with `additionalContext` built from the `ConversationDigest`. The structure is:

```
[Checkpoint]
<SDK's compacted summary from CheckpointMirror>

[Facts]
entity: service = Payments
resourceId: draftMessageId = AAMkAGI2...

[Recent]
Turn 4: User asked... Assistant replied...

[User]
<the current user prompt>
```

This pattern primes context without mutating the user message.

**Trace propagation:** `RunAgentTurn` runs inside the DTS activity span. The ambient `Activity.Current` carries the W3C `traceparent`. The Copilot SDK picks this up so model + tool spans nest as children of the activity span in one distributed trace.

## NotifyApprover

```
In:  NotifyArgs(conversationId, ApprovalRequest)
Out: void
```

Builds a signed approval token (from `SecretNames.HmacSigningKey` via `ISecretProvider`), renders a Teams Adaptive Card and/or actionable email with Approve/Reject action URLs, and sends them via a typed `IHttpClientFactory` client. At-least-once; the approval decision endpoint is idempotent.

## ExecuteApprovedAction

```
In:  ExecArgs(toolName, args, idempotencyKey)
Out: string (tool result for the follow-up turn seed)
```

This activity is the C0 carve-out: the tool was denied inside the Copilot session by `onPreToolUse`, and the orchestrator runs `ExecuteApprovedAction` after human approval.

```mermaid
flowchart TD
    A["IdempotencyEntity.TryBegin(key)<br/>If AlreadyDone - return stored"] --> B
    B["IToolInvoker.InvokeAsync(toolName, args, idempotencyKey)"] --> C
    C["IdempotencyEntity.Complete(key, result)"] --> D["Return result string"]
```

`IToolInvoker` is a thin typed `IHttpClientFactory` client to the MCP server's backend API. It passes the `idempotencyKey` as an `Idempotency-Key` header so the downstream server can dedupe. This does not go through the Copilot session.

After execution, the orchestrator calls `SeedFollowupTurn` to feed the result back into the agent loop, so the model sees what happened and can continue the conversation coherently.

## PersistTranscript

```
In:  TranscriptArgs(conversationId, ownerOid, turnId, index, UserMessage, TurnResult)
Out: void
```

Writes the turn to the Cosmos conversation store:

1. `ITranscriptStore.AppendAsync` — one `MessageRecord` for the user message (role = `user`) and one for the assistant reply (role = `assistant`). The ID is `{turnId}-{role}`, so at-least-once retries upsert rather than duplicate.
2. `IConversationStore.UpsertAsync` — updates `lastActivityAt`, `turnCount`, and `title` if this is the first turn (title is derived from the first user message).

Large message bodies (over `Payload__InlineMaxBytes`) are stored as `PayloadRef` pointers to Blob. Cosmos has a 2 MB item cap; this keeps documents small.

Tool bodies are never written here. The Cosmos store is a display and history model only.

## PersistArtifact

Wraps `IBlobStore.PutAsync` for large mid-turn content produced by a tool. Returns a `PayloadRef`. Exists as a named activity so the orchestrator can call it with standard retry and observability.

## RefreshGitHubToken

Wraps `ITokenBroker` refresh as a standalone activity, giving it DTS-level retry and observability. The underlying logic is the same as step 2 of `RunAgentTurn` but exposed separately for explicit orchestrator refresh before long waits.

## EmitTelemetry

Sends `TurnTelemetry` as an App Insights custom event with the full correlation tag set (`conversationId`, `instanceId`, `turnId`, `sessionId`, `oid`). Called by `RunAgentTurn` after the turn completes, never by the orchestrator.

## IToolInvoker

`IToolInvoker.InvokeAsync(toolName, args, idempotencyKey)` is the worker-side MCP client for out-of-session approved tool execution. It is not exposed to the model. It is the only place in the worker that calls a tool backend directly.

Implemented as a typed `IHttpClientFactory` client with the standard resilience handler, egress allow-list enforcement, and `Idempotency-Key` header forwarding.

## Activity interaction in a turn

```mermaid
sequenceDiagram
    participant Orch as Orchestrator
    participant RT as RunAgentTurn
    participant PT as PersistTranscript
    participant CLI as Copilot CLI
    participant WPS as Web PubSub
    participant OTel as Observability

    Orch->>RT: TurnRequest
    RT->>CLI: Resume/Create session + prime from digest
    loop model responding
        CLI-->>WPS: assistant.message_delta (token stream)
    end
    CLI-->>RT: Full response (session.idle)
    RT->>OTel: ToolInvocation + TurnTelemetry
    RT-->>Orch: TurnResult
    Orch->>PT: TranscriptArgs
    PT->>Cosmos: MessageRecord (user) + MessageRecord (assistant)
    PT->>Cosmos: ConversationSummary update
```

## Security aspects

* **Token never in inputs.** `TurnRequest` carries only `Oid`. The token is fetched inside the activity — it never crosses a DTS boundary.
* **Tool responses never in `TurnResult`.** `TurnResult` has no field for tool bodies. They go from the SDK's telemetry listener to the audit Blob, then the `AuditBlobUri` pointer goes to App Insights. They do not enter entity state, orchestrator custom status, or any durable record.
* **Idempotency on every mutating path.** `RunAgentTurn`, `ExecuteApprovedAction`, `PersistTranscript` (via upsert key), and all webhook-triggered activities are gated by `IdempotencyEntity` or natural upsert semantics.
* **`onPreToolUse` deny before `ExecuteApprovedAction`.** The tool is first denied in-session by the hook, ending the Copilot turn. Only after human approval does `ExecuteApprovedAction` run it — never autonomously.
* **`onPostToolUse` redaction.** Secrets in tool results are redacted before they reach the model context, the audit log, or any other sink.
* **Typed `IHttpClientFactory` clients with egress allow-list.** `NotifyApprover` and `IToolInvoker` cannot call arbitrary hosts. The allow-list is enforced at the HTTP layer.

## See also

* [Orchestrators](07-orchestrators.md) — calls activities with `StdRetry` retry options
* [Copilot](08-copilot.md) — session hooks used by `RunAgentTurn`
* [Entities](05-entities.md) — `IdempotencyEntity` and `TokenLeaseEntity` used by activities
* [Observability](11-observability.md) — `TurnTelemetry` and tool audit
