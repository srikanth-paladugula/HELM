---
title: Contracts Layer
description: Shared data types, constants, and error model used across every project in the durable agent solution.
author: Microsoft
ms.date: 2026-07-17
ms.topic: concept
keywords:
  - contracts
  - data types
  - payloadref
  - records
estimated_reading_time: 8
---

## Purpose

`src/Contracts` contains every shared record type, enum, and constant in the solution. It has no dependencies on any other project — it is the only project everything else can safely reference without creating a cycle.

All types are C# `record`s serialized with `System.Text.Json` (camelCase). No behavior lives here: only shapes, constants, and the error model.

## Components

### PayloadRef — crossing the 1 MB DTS boundary

Azure Durable Task Scheduler has a 1 MB message size limit. Any data that might exceed ~200 KB and cross a DTS boundary (activity input, activity output, entity state) must be wrapped in a `PayloadRef`.

```csharp
public record PayloadRef
{
    public PayloadKind Kind { get; init; }    // Inline | Blob
    public string? Inline { get; init; }      // set when Kind == Inline (≤ 200 KB UTF-8)
    public string? BlobUri { get; init; }     // set when Kind == Blob (private, MI-read)
    public string? ContentType { get; init; }
    public long SizeBytes { get; init; }
    public string Sha256 { get; init; } = ""; // integrity + dedupe
}
```

Producers call `IPayloadStore.PackAsync` (implemented in `Shared`); consumers call `IPayloadStore.UnpackAsync`. Producers never construct a `PayloadRef` directly.

### Conversation and turn types

These are the types that flow through the orchestrator → activity → entity pipeline:

| Type | Role |
|---|---|
| `AgentInput` | Orchestrator startup input: `ConversationId`, `OwnerOid`, `PinnedVersion`, `Persona`. |
| `UserMessage` | A user turn event raised by the API: `Text`, `ClientMsgId`, `SentAt`. |
| `TurnRequest` | Input to `RunAgentTurn`: includes `Oid`, `ConversationId`, `TurnId`, `Persona`, `Prompt` (PayloadRef), `MemoryDigest` (PayloadRef), `IdempotencyKey`. |
| `TurnResult` | Output from `RunAgentTurn`: `AssistantText` (PayloadRef), `Summary`, `NeedsApproval`, `ApprovalRequest?`, `FollowupAt?`, `Terminal`, `Facts`, and checkpoint mirror fields. |

`TurnResult` deliberately does **not** carry tool call bodies. Tool responses are emitted to the observability store (audit Blob + App Insights) by `CopilotTelemetryListener` and never cross the DTS boundary or enter entity state.

### Approval types

```csharp
public record ApprovalRequest(
    string ApprovalId, string ToolName, object Args, string Summary,
    string ApproverOid, DateTimeOffset RequestedAt, TimeSpan Sla);

public record ApprovalDecision(bool Approved, string By, string? Comment, DateTimeOffset DecidedAt);
```

`ToolName` and `Args` are the exact values captured from the SDK `permission.requested` event — not the model's self-reported directive. This is the reliable capture source for what the hook intercepted.

### Structured memory types

These types exist because a prose conversation summary is too lossy for reliable rehydration. Entity IDs, resource handles, and open tasks become blurry in a paragraph but survive exactly as typed facts.

```csharp
public record TurnRecord(
    string TurnId, int Index, string UserText, string AssistantText,
    DateTimeOffset At, IReadOnlyList<MemoryFact> FactsExtracted);

public record MemoryFact(string Kind, string Key, string Value);
// Kind ∈ { entity, decision, openTask, resourceId, preference }

public record CheckpointMirror(string CheckpointId, string Title, string SdkSummary, DateTimeOffset At);

public record ConversationDigest(
    CheckpointMirror? Checkpoint,
    IReadOnlyList<MemoryFact> Facts,
    IReadOnlyList<TurnRecord> RecentTurns);
```

`ConversationDigest` is what the entity returns to the activity for session priming. The three parts are complementary:

* `Checkpoint` — the SDK's own compacted prose summary (broad, lossy, covers the full history up to that point).
* `Facts` — typed facts that accumulate and survive compaction (exact resource IDs, decisions, open tasks).
* `RecentTurns` — verbatim last few turns (exact, covers the gap since the last compaction).

### Telemetry types

```csharp
public record ToolInvocation(
    string ToolCallId, string ToolName, string McpServer, bool Mutating,
    string? IdempotencyKey, int DurationMs, bool Success,
    string? AuditBlobUri);

public record TurnTelemetry(
    string ConversationId, string InstanceId, string TurnId,
    string SessionId, string Oid,
    int PromptTokens, int CompletionTokens, string ApiEndpoint,
    CompactionEvent? Compaction,
    IReadOnlyList<ToolInvocation> Tools);
```

These are emitted to the observability store only. They never enter entity state and are never re-injected as context.

### Compaction types

```csharp
public record CompactionPolicy
{
    public bool InfiniteSessionsEnabled { get; init; } = true;
    public double BackgroundCompactionThreshold { get; init; } = 0.80;
    public bool ProactiveCompactBeforePark { get; init; } = true;
}

public record CompactionEvent(
    string CheckpointId, string Title,
    int? BeforeTokens, int? AfterTokens, DateTimeOffset At);
```

The Copilot CLI manages compaction autonomously at ~80% of the context window. These types let us observe and mirror it — not drive it.

### Turn envelope and agent profile

The model is constrained to return a JSON envelope at the end of every turn. The schema is injected into the system prompt; `ParseTurnEnvelope` (in `Worker/Copilot`) validates and maps it.

```csharp
public record TurnEnvelope(
    string Assistant,
    DirectiveBlock Directives,
    IReadOnlyList<MemoryFact> Facts,
    string CheckpointSummary);

public record DirectiveBlock(
    bool NeedsApproval, ApprovalRequest? Approval,
    string? HandoffTo, PayloadRef? HandoffPayload,
    DateTimeOffset? FollowupAt, bool Terminal);
```

`AgentProfile` maps 1:1 to an SDK native custom agent:

```csharp
public record AgentProfile(
    string Key, string Description, string SystemPrompt,
    IReadOnlyList<string> AllowedTools,
    IReadOnlyList<string> Skills,
    IReadOnlyDictionary<string,object>? McpServers,
    bool Infer, string Model,
    FactExtractionMode FactExtraction);
```

### Conversation store types

These are the Cosmos DB read/write types. They represent the display and history view of a conversation — separate from the entity state, which is the rehydration model.

```csharp
public record ConversationSummary(
    string ConversationId, string OwnerOid, string? Title,
    string Status, DateTimeOffset CreatedAt, DateTimeOffset LastActivityAt, int TurnCount);

public record MessageRecord(
    string Id, string ConversationId, int Index, string Role, PayloadRef Body, DateTimeOffset At);
```

### Constants

All configuration keys and Key Vault secret names are declared here as typed constants. No other file uses a raw string literal for a config key or secret name.

* `ConfigKeys` — one `const string` per `IConfiguration` path (e.g. `public const string DtsEndpoint = "Dts:Endpoint"`).
* `SecretNames` — Key Vault secret names and per-`oid` builders (e.g. `public static string GhToken(string oid) => $"gh-token-{oid}"`).
* `OrchestratorVersions.Current = "v1"` — the version stamp used when starting a new orchestration.

### Error model

All API error responses use RFC 7807 `application/problem+json`:

```json
{
  "type": "https://errors.agent/<slug>",
  "title": "...",
  "status": 409,
  "detail": "...",
  "conversationId": "conv-...",
  "traceId": "..."
}
```

Internal failures surface only a `traceId` — no stack traces reach clients.

## Identifier conventions

| ID | Format | Notes |
|---|---|---|
| `conversationId` | `conv-{guid:N}` | Also the DTS orchestration `InstanceId`. ≤100 chars. |
| `sessionId` | `agent-{conversationId}` | Stable across CLI evictions. |
| `oid` | Entra object ID (guid) | Stable user key; treated as non-PII in logs. |
| `turnId` | `turn-{conversationId}-{n}` | `n` is the monotonic index from `ConversationStateEntity`. |
| `approvalId` | `appr-{guid:N}` | Generated via `ctx.NewGuid()` in the orchestrator — replay-stable. |
| `idempotencyKey` | `ik-{turnId}-{actionName}` | Replay-stable; gates every mutating action. |
| `clientMsgId` | client-supplied guid | Dedupe of double-submitted user messages. |

## Security aspects

* No behavior in this layer means no attack surface here.
* All secret names flow through `SecretNames` constants — a lint rule rejects raw string literals at use sites.
* `PayloadRef.Sha256` provides integrity checking on blob round-trips; a mismatch is a fatal error, not a warning.
* `TurnResult` has no field for tool response bodies — they cannot accidentally be included.
* RFC 7807 error responses include a `traceId` but no stack trace or internal detail, preventing information leakage to clients.

## See also

* [Shared layer](02-shared.md) — implements `IPayloadStore`, `ISecretProvider`, `IConversationStore`
* [Entities](05-entities.md) — stores `ConversationDigest`, `MemoryFact`, `CheckpointMirror`
* [Activities](06-activities.md) — produces and consumes `TurnRequest` / `TurnResult`
