---
title: Copilot CLI Integration
description: The session manager, client factory, session hooks, compaction mirroring, turn envelope parsing, and multi-agent agent profiles.
author: Microsoft
ms.date: 2026-07-19
ms.topic: concept
keywords:
  - copilot sdk
  - session management
  - hooks
  - compaction
  - turn envelope
  - agent profiles
  - acp
estimated_reading_time: 18
---

## Purpose

`src/Worker/Copilot` bridges the durable outer loop (DTS) and the inner agent loop (GitHub Copilot Chat SDK). It owns the CLI client factory, session lifecycle, hook registration, telemetry capture, compaction mirroring, turn envelope parsing, and agent profile mapping.

The seam (`ICopilotClientFactory` / `ICopilotClient` / `ICopilotSession`) has two concrete implementations behind the same interfaces. The **production** design connects to a CLI fleet via `RuntimeConnection.ForUri` (see [CLI topology](#cli-topology)). The **self-hosted** implementation ([Local ACP adapter](#local-acp-adapter-self-hosted-cli)) spawns a single GitHub Copilot CLI process and speaks the Agent Client Protocol over stdio — used for local development and single-node deployments, selected by the `Cli__UseAcp` flag.

The files in this layer:

| File | Purpose |
| --- | --- |
| `CopilotAbstractions.cs` | Interfaces: `ICopilotClientFactory`, session manager |
| `TurnEnvelopeParser.cs` | Parses and validates the structured-output envelope |
| `PrimePromptBuilder.cs` | Assembles the `[Checkpoint]+[Facts]+[Recent]+[User]` prime prompt |
| `CopilotTelemetryMapper.cs` | Builds `ToolInvocation` and `TurnTelemetry` from SDK events |
| `ToolPolicy.cs` | Allow-list logic for `onPreToolUse` |
| `SecretRedactor.cs` | Pattern-based redaction for `onPostToolUse` |
| `CopilotAuthException.cs` | `ReLinkRequiredException` and related types |
| `RateLimitedException.cs` | Surfaced when the SDK reports a rate-limit response |
| `Acp/AcpConnection.cs` | NDJSON JSON-RPC transport over the CLI process stdio |
| `Acp/AcpCopilotClient.cs` | ACP `ICopilotClient`: `initialize` + `session/new`, streaming aggregation |
| `Acp/AcpCopilotSession.cs` | ACP `ICopilotSession`: `session/prompt` / `session/cancel` |
| `Acp/AcpCopilotClientFactory.cs` | Spawns `copilot --acp --stdio`; one client per replica |
| `Acp/CopilotCliOptions.cs` | `Cli` options for the self-hosted adapter (`UseAcp`, `Path`, `Model`, …) |

## CLI topology

```mermaid
graph TD
    Worker["Agent Worker<br/>Container App"] -->|JSON-RPC over VNet| CLI1["Copilot CLI replica 1<br/>Azure Files session state"]
    Worker -->|JSON-RPC over VNet| CLI2["Copilot CLI replica 2<br/>Azure Files session state"]
    CLI1 -->|GitHub API| Model["Model"]
    CLI2 -->|GitHub API| Model
    CLI1 --> MCP["MCP servers<br/>internal"]
    CLI2 --> MCP

    style CLI1 fill:#f0f0f0
    style CLI2 fill:#f0f0f0
```

* ≥2 CLI replicas run as an internal Container App service, accessible only on the VNet.
* Session state persists on Azure Files (`/root/.copilot/session-state`). Any replica can resume any session — correctness does not depend on routing.
* `conversationId`-based affinity is a warm-cache optimization only: it lands on the replica most likely to already hold the live session, but the system is correct regardless.

## ICopilotClientFactory

```csharp
public interface ICopilotClientFactory {
    CopilotClient For(string conversationId);
}
```

Returns a `mode:"empty"` client per replica. `mode:"empty"` is a security requirement for shared servers — it means no ambient logged-in user. Per-session GitHub token and tool set are passed at `CreateSession` time, not at client construction time.

The connection uses `RuntimeConnection.ForUri(host:port)` (not the legacy `cliUrl`).

## Session manager and digest priming

```mermaid
flowchart TD
    A["sessionId = 'agent-' + conversationId"] --> B
    B["client.ResumeSessionAsync(sessionId)"] -->|session exists| C["Use existing session"]
    B -->|not found / evicted| D["CreateSessionAsync(config)"]
    D --> E{Is new session AND digest not empty?}
    E -->|Yes| F["Build prime prompt:<br/>Checkpoint + Facts + Recent + User"]
    E -->|No| G["Use userPrompt as-is"]
    F --> H["Pass via onSessionStart.additionalContext"]
    G --> H
    H --> I["session.SendAndWaitAsync(prompt)"]
```

`CreateSessionAsync` config:

```csharp
new SessionConfig {
    SessionId    = sessionId,
    Model        = profile.Model,
    GitHubToken  = token,           // per-user; not on the client
    AvailableTools = profile.AllowedTools,
    SystemPrompt = profile.SystemPrompt,
    customAgents = allProfiles,     // all AgentProfile values → native SDK custom agents
    agent        = persona,         // active persona ("base" by default)
    hooks        = sessionHooks,
    streaming    = true,
    InfiniteSessions = new {
        Enabled = true,
        BackgroundCompactionThreshold = cfg.BackgroundCompactionThreshold
    }
}
```

The session ID is stable across evictions — the CLI resumes to the same session so compaction checkpoints persist.

## Session hooks

Hooks are the runtime enforcement layer. They run synchronously inside `RunAgentTurn`. Do not block them for a durable wait.

| Hook | What it does |
|---|---|
| `onPreToolUse` | Checks the tool name against `AgentProfile.AllowedTools`. If out-of-allow-list, returns `"deny"`. If in-allow-list but flagged as high-impact mutating, captures the exact tool call (`toolName`, `args`, `toolCallId`) from the `permission.requested` event, calls `respondToPermission(deny)` to end the turn cleanly, and sets a flag that `RunAgentTurn` picks up to populate `TurnResult.ApprovalRequest`. |
| `onPostToolUse` | Runs `SecretRedactor` on the tool result before it reaches context. Writes the raw (pre-redaction) request + response to the audit Blob if `Telemetry__CaptureToolBodies = true`. Sets `AuditBlobUri` in the `ToolInvocation` record. Returns `modifiedResult` (the redacted version). |
| `onUserPromptSubmitted` | Input guardrails: PII redaction, prompt-injection screening. Returns the modified prompt or blocks the turn if the input violates a policy. |
| `onSessionStart` | Delivers the rehydration `additionalContext` (`[Checkpoint]+[Facts]+[Recent]`) when the session is new. Keeps the context injection separate from the user prompt. |
| `onErrorOccurred` | Surfaces `ReLinkRequiredException` (from GitHub 401), alerts, and logs the error with correlation tags. |
| `onPostToolUseFailure` | Captures tool failure telemetry. |

### Why the durable wait is not in a hook

A hook runs inside the `RunAgentTurn` activity, which has no `TaskOrchestrationContext`. `WaitForExternalEvent` is an orchestrator-only API. Holding the CLI session open for a multi-day approval would also hit the 30-minute idle eviction.

The hook's job is to **capture and deny** — it captures the tool call exactly and denies it (ending the turn). The orchestrator does the durable wait after the activity returns.

## CopilotTelemetryListener

This listener attaches to the SDK `TelemetryConfig` and captures:

* **`assistant.usage`** events — prompt/completion token counts, `apiEndpoint`.
* **Tool lifecycle events** — per-tool: name, MCP server, duration, success/fail.
* **`session.compaction_start` / `session.compaction_complete`** — signals that the SDK compacted the context this turn. `RunAgentTurn` reads the produced checkpoint file and returns it in `TurnResult` for the orchestrator to mirror.

The listener builds `ToolInvocation` records (metadata only — bodies are the hook's domain) and a `TurnTelemetry` rollup. These are emitted to the observability store only. They never enter entity state and are never re-injected.

The listener runs inside the activity span, observing the SDK. It does not route anything back to DTS.

## Turn envelope

Every model response ends with a structured-output JSON envelope. `TurnEnvelopeParser` validates it against the expected schema and returns a `TurnEnvelope`:

```json
{
  "assistant": "Found 3 open Sev-2 incidents...",
  "directives": {
    "needsApproval": false,
    "terminal": false,
    "followupAt": null
  },
  "facts": [
    { "kind": "entity",     "key": "service",   "value": "Payments" },
    { "kind": "resourceId", "key": "draftId",   "value": "AAMkAGI2..." }
  ],
  "checkpointSummary": "User asked for Sev-2 summary and draft..."
}
```

**Malformed envelope fallback:** if the structured output is absent or fails validation, `TurnEnvelopeParser` treats the full response as `assistant`, sets `terminal = false`, `facts = []`, `checkpointSummary = <truncated response>`, and emits an `envelope_parse_failed` telemetry warning. The turn completes — a parse failure never drops the conversation.

**Checkpoint summary source:** the default is `SdkNative` — `RunAgentTurn` reads the latest file from `CopilotSession.WorkspacePath/checkpoints/` written by the CLI. The envelope's `checkpointSummary` is the fallback for when no SDK checkpoint exists yet (early turns before the first compaction). The `Turn__CheckpointSummarySource` config key selects the source.

## Agent profiles and native custom agents

Each `AgentProfile` (configuration, loaded from `Agent__ProfilesPath` at worker start) maps 1:1 to an SDK native custom agent:

```
AgentProfile.Key          → customAgent.name
AgentProfile.Description  → customAgent.description  (runtime auto-delegation uses this)
AgentProfile.SystemPrompt → customAgent.prompt
AgentProfile.AllowedTools → customAgent.tools         (least-privilege per persona)
AgentProfile.Skills       → customAgent.skills
AgentProfile.McpServers   → customAgent.mcpServers
AgentProfile.Infer        → customAgent.infer         (true = runtime may auto-select this agent)
AgentProfile.Model        → model for this persona
```

All profiles are passed as `customAgents` on `CreateSession`. The `agent` field selects the active one (default `"base"`). When the runtime auto-delegates to a specialist (e.g. researcher → editor), `subagent.selected`, `subagent.started`, `subagent.completed` events feed the telemetry trace.

Adding a new agent persona is a configuration change, not a code change.

**Tool enforcement at two levels:**

1. `customAgent.tools` allow-list — the CLI enforces this at session creation; the model cannot call tools outside the list.
2. `onPreToolUse` hook — the hard runtime gate. Even if a tool slips past the session config, the hook denies it.

## Compaction and checkpoint mirroring

```mermaid
sequenceDiagram
    participant CLI as Copilot CLI
    participant Listen as CopilotTelemetryListener
    participant RAT as RunAgentTurn
    participant Orch as Orchestrator
    participant Entity as ConversationStateEntity

    Note over CLI: Context reaches ~80%
    CLI->>Listen: session.compaction_start
    CLI->>CLI: Compact — write checkpoint file
    CLI->>Listen: session.compaction_complete
    Listen->>RAT: set CompactionThisTurn = true
    RAT->>RAT: Read checkpoint file from workspace
    RAT-->>Orch: TurnResult { CheckpointId, CheckpointTitle, CheckpointSummary }
    Orch->>Entity: RecordCheckpoint(CheckpointMirror)
```

Most turns produce no compaction (the SDK compacts near 80% of the context window). Between checkpoints, `RecentTurns` from `AppendTurn` carry the delta. Only when a compaction fires does `RecordCheckpoint` replace the prior mirror.

Proactive compaction (`ProactiveCompactBeforePark = true`) calls `session.Rpc.Compaction.Compact()` before parking on a long approval wait, to ensure the checkpoint is fresh.

## Local ACP adapter (self-hosted CLI)

The self-hosted adapter under `src/Worker/Copilot/Acp` implements the same `ICopilotClientFactory` / `ICopilotClient` / `ICopilotSession` seam against a locally-spawned GitHub Copilot CLI running as an [Agent Client Protocol (ACP)](https://agentclientprotocol.com) server. It is used for local development and single-node runs, where a `RuntimeConnection.ForUri` CLI fleet is not available. It is selected by the `Cli__UseAcp` configuration flag; when unset, the worker keeps the production seam (or the deployment placeholder).

### Transport and topology

```mermaid
graph TD
    Factory["AcpCopilotClientFactory"] -->|spawns once per replica| Proc["copilot --acp --stdio<br/>child process"]
    Factory --> Client["AcpCopilotClient"]
    Client -->|NDJSON JSON-RPC over stdio| Conn["AcpConnection"]
    Conn --> Proc
    Proc -->|GitHub API| Model["Model"]
    Proc --> MCP["MCP servers"]

    style Proc fill:#f0f0f0
```

* `AcpCopilotClientFactory` lazily spawns **one** `copilot --acp --stdio` process per replica and shares it across conversations (one client per replica; per-`conversationId` affinity is not needed because a single process serves all sessions). The launch line is `copilot --acp --stdio --no-auto-update --log-level error [--model <m>] [--allow-all-tools]`.
* `AcpConnection` frames messages as newline-delimited JSON (NDJSON) over the process's stdin/stdout. It correlates request/response pairs by `id`, routes agent→client requests (`session/request_permission`) to a handler, and fans out one-way `session/update` notifications.
* Authentication is **ambient**: the CLI uses the developer machine's existing Copilot login, so no per-user GitHub token is injected. `SessionConfig.GitHubToken` is ignored by this adapter.

### Prompt-turn flow

```mermaid
sequenceDiagram
    participant RAT as RunAgentTurn
    participant Client as AcpCopilotClient
    participant Conn as AcpConnection
    participant CLI as copilot --acp --stdio

    RAT->>Client: CreateSessionAsync(config)
    Client->>Conn: initialize (once per process)
    Conn->>CLI: initialize
    Client->>Conn: session/new { cwd, mcpServers }
    Conn->>CLI: session/new
    CLI-->>Client: { sessionId }
    RAT->>Client: SendAndWaitAsync(prompt)
    Client->>Conn: session/prompt { sessionId, prompt }
    loop Streaming
        CLI-->>Client: session/update (agent_message_chunk)
        Client->>Client: append chunk text
    end
    CLI-->>Client: session/prompt result { stopReason }
    Client-->>RAT: aggregated assistant text
```

### Mapping to the seam

| Abstraction member | ACP behavior |
| --- | --- |
| `CreateSessionAsync` | `initialize` (once per process) then `session/new`; returns an `AcpCopilotSession` bound to the ACP-assigned `sessionId`. |
| `ResumeSessionAsync` | ACP assigns its own session ids and the adapter keeps no worker-id→ACP-id map, so it throws `InvalidOperationException` — `RunAgentTurn` falls back to create + digest priming, and cross-turn continuity comes from the digest, not ACP session resume. |
| `SendAndWaitAsync` | `session/prompt`; aggregates streamed `agent_message_chunk` text until the `stopReason` result. Maps auth-like errors to `CopilotAuthException` and rate-limit errors to `RateLimitedException`. |
| `AbortAsync` | `session/cancel` notification. |
| `SendAsync` | Best-effort follow-up `session/prompt` (steer/enqueue). |
| `session/request_permission` | Auto-approved when `Cli__AllowAllTools` is set (non-interactive turns); otherwise cancelled. The durable high-impact approval path (§8.4) is enforced out-of-session and is not modeled by the local adapter. |

### Configuration

| Key | Meaning |
| --- | --- |
| `Cli__UseAcp` | Activates the ACP adapter instead of the production/placeholder client factory. |
| `Cli__Path` | Path to the `copilot` executable; empty resolves `copilot` from `PATH`. |
| `Cli__Model` | Model passed via `--model` (e.g. `gpt-4.1`, or `auto`). |
| `Cli__AllowAllTools` | Adds `--allow-all-tools` so tool calls run without interactive approval. |
| `Cli__WorkspaceRoot` | Working directory (trusted dir) the CLI is launched in. |

### Durable gates in the self-hosted worker

The self-hosted worker also registers a Durable Task **client** so the entity-backed gates run for real instead of as placeholders: `DurableIdempotencyGate` (§9.3) reaches `IdempotencyEntity` and `DurableTokenLeaseGate` (§9.2) reaches `TokenLeaseEntity`, both via `client.Entities` signal + state read. Steering/cancel over the Web PubSub control channel is a no-op in this mode (it requires the Web PubSub client SDK), and the local token broker returns an ambient-auth placeholder.

## Security aspects

* **`mode:"empty"` is required.** A `mode:"default"` client on a shared server would carry the ambient host user's GitHub identity, allowing model calls to impersonate the server operator instead of the user. `mode:"empty"` enforces per-session isolation.
* **Per-session `gitHubToken` and `availableTools`.** Each session is isolated: a token for user A cannot be used in a session for user B. The allow-list is set per session, not globally.
* **`onPreToolUse` as the hard gate.** Even if an agent profile's `tools` allow-list is misconfigured, the hook provides a second enforcement layer.
* **`SecretRedactor` in `onPostToolUse`.** Tool results may contain secrets returned by an API (e.g. a generated password, an API key in a response body). The hook redacts these before they enter model context, the audit Blob, or any log.
* **`onUserPromptSubmitted` for prompt injection.** The hook screens user input before it reaches the model, providing a defense-in-depth layer against prompt injection attacks that attempt to override the agent's instructions.
* **CLI is VNet-internal only.** No inbound route from the public internet reaches the CLI service. The JSON-RPC connection from worker to CLI crosses only the Container Apps internal network.
* **The local ACP adapter is for development / single-node use.** Because it shares one ambiently-authenticated CLI process across sessions, it does not provide the per-session `mode:"empty"` isolation the production fleet enforces. It must not be used for multi-tenant production; the `Cli__UseAcp` flag keeps it opt-in.

## See also

* [Activities](06-activities.md) — `RunAgentTurn` uses this entire layer
* [Entities](05-entities.md) — `ConversationStateEntity.GetDigest` feeds the prime prompt; the ACP worker's `DurableIdempotencyGate` / `DurableTokenLeaseGate` reach `IdempotencyEntity` / `TokenLeaseEntity`
* [MCP servers](09-mcp.md) — the tool backends the CLI calls
* [Observability](11-observability.md) — `CopilotTelemetryListener` output
