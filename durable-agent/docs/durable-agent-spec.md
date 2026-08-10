# Durable Agent — Implementation Specification

> **Purpose of this document.** A complete, layer-by-layer build specification for a durable, multi-turn AI agent built on the **GitHub Copilot Chat SDK** (inner agent loop) and the **Azure Durable Task Scheduler** (outer durable plan). It is written to be fed directly to the **GitHub Copilot CLI** to generate code. Every layer includes interfaces, data contracts, behavior, edge cases, and the specific challenge-mitigation each component implements.
>
> **Audience for generation:** an AI coding agent. Sections are self-contained and reference each other by ID (e.g. `§8.2`, `[C3]`). Acceptance criteria per layer are in `§21`.

---

## 0. How to Use This Document with Copilot CLI

Generate the solution incrementally, one project at a time, in dependency order:

1. `§2` — scaffold the solution and projects.
2. `§3` + `§4` — generate the shared **Contracts** project first (every other project depends on it).
3. `§9` (entities) and `§10` (activities) — the worker's leaf components.
4. `§8` (orchestrators) — depends on entities + activities.
5. `§6` (API) — depends on Contracts + the DTS client.
6. `§7`, `§11`, `§12`, `§13` — linking, Copilot, MCP, streaming.
7. `§14`–`§19` — storage wiring, observability, networking, config, deployment.
8. `§21` — generate tests from the acceptance criteria.

> **Step-by-step build playbook:** `durable-agent-implementation-plan.md` (companion file) sequences this into **ordered, copy-paste GitHub Copilot CLI prompts** — one per component, in dependency order, each referencing the spec sections and acceptance criteria below.

**Suggested prompt pattern per component:**
> "Using `durable-agent-spec.md` §10.1, implement the `RunAgentTurn` activity in `src/Worker/Activities/RunAgentTurn.cs`. Honor the idempotency, token-fetch, and session-rehydration behavior exactly as specified. Generate xUnit tests from §21.3."

**Target stack (chosen; adapt if your prompt says otherwise):**

| Concern | Choice |
|---|---|
| Language / runtime | C# / **.NET 10** (LTS; .NET 8 LTS ends Nov 2026) |
| Durable orchestration | `Microsoft.DurableTask` SDK (Client + Worker) targeting **Durable Task Scheduler** backend |
| Inner agent | GitHub Copilot **.NET** SDK → headless Copilot CLI over `cliUrl` |
| Hosting | Azure Container Apps (VNet-integrated) |
| Secrets | Azure Key Vault (RBAC) |
| Streaming | Azure Web PubSub (or SignalR Service) |
| Conversation store | Azure Cosmos DB (NoSQL) — transcript + list/metadata (§14.7) |
| Configuration | Azure App Configuration (non-secret only) — per-env labels; secrets read direct from Key Vault + in-memory cache (§14.8) |
| IaC | Bicep |
| Auth (users) | Microsoft Entra ID (OIDC) |
| Auth (model) | Per-user GitHub OAuth token |

---

## 1. Architecture Overview (Revised — Challenge-Driven)

This revision differs from a naive design specifically to neutralize the ten challenges in `§17`. The non-obvious decisions:

| # | Decision | Neutralizes |
|---|---|---|
| D1 | **Side-by-side orchestrator versioning** — orchestrator names are version-suffixed (`AgentOrchestrator_v1`); a router maps each conversation to a pinned version captured at start. Concrete versioned types share a `BaseOrchestrator` for **deterministic helpers only** — the durable call sequence stays per-version (§8.1). | Versioning-mid-wait (`C1`) |
| D2 | **Idempotency is a first-class subsystem** — an `IdempotencyEntity` + replay-stable keys gate every mutating activity and tool call. | Duplicate side-effects (`C2`) |
| D3 | **Structured conversation memory** — `ConversationStateEntity` stores typed turn records + an explicit fact store, not a prose blob. | Lossy rehydration (`C3`) |
| D4 | **Blob-backed payload envelope** — a uniform `PayloadRef` type carries inline-or-blob data through every DTS boundary. | 1 MB ceiling (`C4`) |
| D5 | **Per-`oid` token lease** — `TokenLeaseEntity` serializes refresh; activities never see raw tokens in inputs. | Token races / leakage (`C5`) |
| D6 | **Two delivery planes** — durable `customStatus` for milestones, non-durable Web PubSub for token streaming. | Streaming vs replay (`C6`) |
| D7 | **Conversation TTL + resume-from-digest** — autopurge + a TTL timer; cold conversations rehydrate as fresh instances. | Idle-instance scale (`C7`) |
| D8 | **CLI fleet with affinity + shared session disk** — ≥2 replicas, `conversationId`-affinity routing, Azure Files fallback. | CLI SPOF / affinity (`C8`) |
| D9 | **Mandatory correlation middleware** — `conversationId`+`instanceId`+`sessionId`+`oid` injected into every span. | Cross-layer observability (`C9`) |
| D10 | **Least-privilege MCP + approval gate on mutations** — high-impact tools require a durable approval. | Blast radius (`C10`) |
| D11 | **Full-fidelity telemetry from the SDK `TelemetryConfig`** — inner-loop tool calls/responses captured as OpenTelemetry spans + `assistant.usage` events, exported via OTLP for audit/compliance only (not in the entity, not re-injected). Copilot spans share **one distributed trace** with the DurableTask orchestration/activity spans, surfaced in **Grafana** (traces+metrics+logs, §15.6) with a deep-link to the DTS dashboard for control actions. | Total observability + unified tracing in Grafana (`F1`) |
| D12 | **SDK-managed compaction; we mirror checkpoints** — the Copilot CLI compacts automatically (~80%) and writes a checkpoint summary to the session workspace; the durable digest only **mirrors the latest checkpoint** for rehydration. We set no thresholds — the only knobs are persistent sessions + an optional proactive `/compact`. | Context rot (`F2`) |
| D13 | **Native session hooks** — `onPreToolUse`/`onPostToolUse`/`onUserPromptSubmitted`/`onError…` implement tool enforcement, the durable-approval routing (deny→orchestrator), secret redaction, audit capture, and input guardrails. | Blast radius + guardrails (`C10`, Tier-3) |
| D14 | **Native Custom Agents (v1 multi-agent)** — `AgentProfile` maps 1:1 to SDK `customAgents`; the runtime auto-delegates in-turn. Durable cross-turn hand-offs (`SpecialistOrchestrator`, `handoffTo`) are **deferred to v2**. | Persona fidelity + multi-agent (`F1`) |

**The invariant (precise statement):** the model never knows DTS exists; DTS never executes a tool call **via the Copilot session**. The sole carve-out is `ExecuteApprovedAction` (§10.3/C0): a high-impact tool is **denied inside the session** and re-executed **out-of-session** via `IToolInvoker` after explicit human approval. This carve-out is deliberate and preserves the invariant's intent — DTS still never sees a tool call on the model's hot path; the approved tool runs as a separate worker activity, not through the Copilot CLI. Telemetry is a **read-only side channel** emitted by the SDK — it observes tool calls, it does not let DTS orchestrate them, so the invariant holds.

```
                    Entra ID ─────────────┐ (OIDC)
                                          ▼
 User ──HTTPS──▶ Front Door+WAF ─▶ APIM ─▶ Agent API ──┬─▶ DTS Client (gRPC+MI) ─▶ Durable Task Scheduler
                                                       │                                   │ push
 Approver ──────────────────────────────▶ /approvals ─┤                                   ▼
 Web PubSub ◀──token stream── Agent API ◀──────────────┘                          Agent Workers
                                                                                  (orchestrators,
   GitHub OAuth ─(one-time link)─▶ Link Service ─▶ Key Vault                       entities, activities)
                                                                                          │ JSON-RPC (VNet)
                                                                                          ▼
                                                                                  Copilot CLI fleet ─▶ Model
                                                                                          │
                                                                                  MCP tool servers
```

---

## 2. Solution &amp; Project Structure

```
durable-agent/
├─ src/
│  ├─ Contracts/                  # §4 — shared DTOs, enums, PayloadRef, error model. No deps.
│  ├─ Api/                        # §6 — ASP.NET Core minimal API: controllers, middleware, auth
│  │  ├─ Controllers/
│  │  ├─ Middleware/              # correlation (§3.4), auth (§6.2), error handler (§3.5)
│  │  └─ Streaming/               # §13 — Web PubSub negotiate + publisher
│  ├─ Linking/                    # §7 — GitHub OAuth web-flow + token persistence
│  ├─ Worker/                     # §8–§11 — Durable Task worker host
│  │  ├─ Orchestrators/          # §8 — BaseOrchestrator + version-suffixed concrete orchestrators + router
│  │  ├─ Entities/               # §9 — ConversationState, TokenLease, Idempotency, ApprovalRegistry
│  │  ├─ Activities/             # §10 — RunAgentTurn, NotifyApprover, ExecuteApprovedAction, ...
│  │  └─ Copilot/                # §11 — CLI client factory, session manager, digest priming
│  ├─ Mcp.Graph/                  # §12 — example MCP server (Microsoft Graph), least-privilege
│  └─ Shared/                     # cross-cutting: KeyVault/secrets, Blob, HTTP+resilience, telemetry, options binding
├─ tests/
│  ├─ Worker.Tests/              # §21 — orchestrator replay + activity unit tests
│  └─ Api.Tests/                 # §21 — controller + auth tests
├─ infra/                        # §19 — Bicep modules
│  ├─ main.bicep
│  └─ modules/                   # dts, containerapps, keyvault, storage, webpubsub, monitor, network
├─ docs/
│  └─ durable-agent-spec.md      # this file
└─ azure.yaml                    # azd / pipeline entrypoint
```

**Project dependency rule:** `Contracts` depends on nothing. `Api`, `Worker`, `Linking`, `Mcp.*` depend on `Contracts` and `Shared`. Nothing depends on `Api`.

**Naming convention:** folders/projects use the short domain name (no product prefix). To keep assembly and namespace identity qualified (and avoid collisions with framework/third-party types like `Api`/`Shared`), each project sets `<RootNamespace>DurableAgent.<Folder></RootNamespace>` and `<AssemblyName>DurableAgent.<Folder></AssemblyName>` (e.g. folder `Worker` → namespace/assembly `DurableAgent.Worker`). The solution is `DurableAgent`.

---

## 3. Cross-Cutting Conventions

### 3.1 Identifiers

| ID | Format | Notes |
|---|---|---|
| `conversationId` | `conv-{guid:N}` | **Is** the orchestration `InstanceId`. ≤100 chars, printable ASCII (DTS rule). |
| `sessionId` (Copilot) | `agent-{conversationId}` | Stable across CLI session evictions. |
| `oid` | Entra object id (guid) | Stable user key; never PII in logs. |
| `turnId` | `turn-{conversationId}-{n}` | `n` = monotonic turn index from `ConversationStateEntity`. |
| `approvalId` | `appr-{guid:N}` | Generated via `ctx.NewGuid()` in the orchestrator (replay-stable). |
| `idempotencyKey` | `ik-{turnId}-{actionName}` | Replay-stable; gates mutating actions (`§9.3`). |
| `clientMsgId` | client-supplied guid | Dedupe of double-submits (`§8.4`). |

### 3.2 Versioning

- Orchestrator types are suffixed: `AgentOrchestrator_v1`. (`SpecialistOrchestrator` is **v2** — §8.5.)
- Concrete versioned types inherit an abstract `BaseOrchestrator` that holds **only pure deterministic helpers**; the durable call sequence stays in each concrete `AgentOrchestrator_vN` (`§8.1`).
- A constant `OrchestratorVersions.Current = "v1"` lives in `Contracts`.
- `AgentInput` carries `PinnedVersion`; the router (`§8.1`) dispatches by it. **Never** change a deployed version's call sequence — ship `_v2` instead.

### 3.3 Error model

All API errors use RFC 7807 `application/problem+json`:
```json
{ "type": "https://errors.agent/<slug>", "title": "...", "status": 409,
  "detail": "...", "conversationId": "conv-...", "traceId": "..." }
```
Internal failures map to `traceId` only (no stack traces to clients).

### 3.4 Correlation (mandatory — mitigates C9)

A middleware (`CorrelationMiddleware`) and a worker `ITelemetryInitializer` stamp **every** log/span/metric with: `conversationId`, `instanceId`, `oid`, `turnId`, and (inside activities) `sessionId`. Propagate via `Activity.Current.AddTag(...)`. No component may emit telemetry without these where applicable. See `§15`.

### 3.5 Retry policy defaults

| Activity class | Max attempts | Backoff | Notes |
|---|---|---|---|
| Read-only (token fetch, blob read) | 5 | 2s → ×2 → 60s cap | transient only |
| Copilot turn (`RunAgentTurn`) | 3 | 3s → ×2 → 30s | 401 triggers refresh sub-step, not a blind retry (`§10.1`) |
| Mutating (`ExecuteApprovedAction`) | 3 | 5s → ×2 → 60s | **must** be idempotent (`§9.3`) |
| Notify (`NotifyApprover`) | 5 | 5s → ×2 | at-least-once delivery acceptable |

**HTTP-transport resilience is separate from this table.** The retries above are the **activity-level** (DTS) durable backstop. A *single* outbound HTTP call **inside** an activity is wrapped by the **standard resilience handler** (per-attempt/total timeout, short bounded retry with jitter, circuit breaker) from `§14.4`. Keep transport retries short (seconds) so DTS remains the durable, long-horizon retry authority.

### 3.6 Azure credential strategy (prod = User-Assigned MI; local = DefaultAzureCredential)

A single `AzureCredential` (in `Shared`) is the **one** `TokenCredential` every Azure SDK client and the App Configuration provider use — no per-service credential wiring, no secrets, no connection strings.

- **Production (running in Azure):** a **User-Assigned Managed Identity (UAMI)** — `new ManagedIdentityCredential(clientId: cfg.Azure.ManagedIdentityClientId)`. Pinning the UAMI `clientId` is **deterministic** when a Container App has more than one identity attached (unlike system-assigned/ambient resolution).
- **Local dev / test:** `new DefaultAzureCredential()` — chains the developer's Azure CLI / Visual Studio / VS Code sign-in.
- **Selection:** by `ASPNETCORE_ENVIRONMENT` (`Development` → `DefaultAzureCredential`; otherwise UAMI). `Azure__ManagedIdentityClientId` (`§18`) supplies the UAMI clientId in Azure.
- **Applies to every Azure boundary:** DTS gRPC, Key Vault (`ITokenBroker`/`ISecretProvider`), Blob, Cosmos, App Configuration, Web PubSub, App Insights ingestion — and acquiring Entra tokens for **external Entra-protected apps**. Per-user **GitHub** access stays OAuth (`§7`), never MI.
- **RBAC:** the `§18` role assignments target the **UAMI(s)** attached to `agent-api` / `agent-worker`; the same UAMI(s) are provisioned via infra (`§19`).

### 3.7 Constants (no magic strings)

Every **configuration key** (`§18`) and **Key Vault secret name** (`§14.1`) is declared once as a `const`/static builder in `Contracts` — never a literal at the use site.

- `ConfigKeys` — one `const string` per `§18` setting in `IConfiguration` path form, e.g. `public const string DtsEndpoint = "Dts:Endpoint";`, `public const string SecretsCacheTtlSeconds = "Secrets:CacheTtlSeconds";`, `public const string AzureManagedIdentityClientId = "Azure:ManagedIdentityClientId";`.
- `SecretNames` — the Key Vault secret names, incl. per-`oid`/per-source builders, e.g. `public static string GhToken(string oid) => $"gh-token-{oid}";`, `public static string WebhookSign(string source) => $"webhook-sign-{source}";`, `public const string HmacSigningKey = "hmac-signing-key";`.
- Options binding (`§14.8`), `ISecretProvider` (`§14.5`), and `ITokenBroker` (`§7.3`) reference these constants exclusively; a review/lint rule rejects raw config/secret string literals.

---

## 4. Data Contracts (`Contracts`)

All types are records, JSON-serialized (System.Text.Json, camelCase). Anything crossing a DTS boundary that may exceed ~200 KB MUST be a `PayloadRef` (D4).

### 4.1 PayloadRef (the 1 MB-ceiling envelope — mitigates C4)

```csharp
/// Carries data through a DTS boundary either inline or as a blob pointer.
public record PayloadRef
{
    public PayloadKind Kind { get; init; }          // Inline | Blob
    public string? Inline { get; init; }            // set when Kind == Inline (≤ 200 KB UTF-8)
    public string? BlobUri { get; init; }           // set when Kind == Blob (private, MI-read)
    public string? ContentType { get; init; }       // e.g. application/json, text/markdown
    public long SizeBytes { get; init; }
    public string Sha256 { get; init; } = "";       // integrity + dedupe
}
public enum PayloadKind { Inline, Blob }
```
**Rule:** producers call `IPayloadStore.Pack(content)` → returns `PayloadRef` (inline if ≤200 KB, else uploads to Blob). Consumers call `IPayloadStore.Unpack(payloadRef)` → returns bytes/string. Implemented in `Shared` (`§14.3`).

### 4.2 Conversation &amp; turn

```csharp
public record AgentInput(string ConversationId, string OwnerOid, string PinnedVersion, string Persona = "base");  // v1: "base" (native auto-delegation, §11.8)

public record UserMessage(string Text, string ClientMsgId, DateTimeOffset SentAt);

public record TurnRequest(
    string Oid, string ConversationId, string TurnId, string Persona,
    PayloadRef Prompt, PayloadRef MemoryDigest, string IdempotencyKey);

public record TurnResult(
    PayloadRef AssistantText, string Summary,
    bool NeedsApproval, ApprovalRequest? ApprovalRequest,
    string? HandoffTo, PayloadRef? HandoffPayload,   // v2 (durable hand-off; ignored in v1, §8.5)
    DateTimeOffset? FollowupAt, bool Terminal,
    IReadOnlyList<MemoryFact> Facts,                  // extracted by the turn envelope (§11.6)
    string? CheckpointId, string? CheckpointTitle, string? CheckpointSummary); // SDK-native summary or envelope fallback (§11.5/§11.6)
// NOTE: tool calls/responses are NOT carried in TurnResult — they are emitted directly to the
// observability store as ToolInvocation telemetry (audit-only, §4.5/§15.4).
```

### 4.3 Approvals

```csharp
public record ApprovalRequest(string ApprovalId, string ToolName, object Args, string Summary,  // ToolName+Args captured from permission.requested (§8.4)
                              string ApproverOid, DateTimeOffset RequestedAt, TimeSpan Sla);
public record ApprovalDecision(bool Approved, string By, string? Comment, DateTimeOffset DecidedAt);
```

### 4.4 Structured memory (mitigates C3; rehydration mirror only — tool responses are NOT stored here)

```csharp
public record TurnRecord(string TurnId, int Index, string UserText, string AssistantText,
                         DateTimeOffset At, IReadOnlyList<MemoryFact> FactsExtracted);

/// Typed, durable facts re-injected on session rehydration — NOT prose.
public record MemoryFact(string Kind, string Key, string Value);
//   Kind ∈ { entity, decision, openTask, resourceId, preference }

/// The durable digest MIRRORS the SDK's last checkpoint (compaction is SDK-primary, §11.5).
/// It carries only what re-primes an evicted session — never tool-response bodies
/// (those are audit-only in the observability store, §15.4).
public record CheckpointMirror(string CheckpointId, string Title, string SdkSummary, DateTimeOffset At);

public record ConversationDigest(
    CheckpointMirror? Checkpoint,             // the SDK's compacted summary at the last checkpoint
    IReadOnlyList<MemoryFact> Facts,          // durable fact store (survives compaction)
    IReadOnlyList<TurnRecord> RecentTurns);   // a few recent turns for continuity
```

### 4.5 Telemetry &amp; tool trace (sourced from the SDK `TelemetryConfig`; audit-only — `§15`)

```csharp
/// One inner-loop tool call, captured from the SDK's OpenTelemetry spans (§15.2) and emitted to the
/// OBSERVABILITY STORE ONLY (App Insights + audit Blob). Never persisted to the durable entity and
/// never re-injected into context (audit/compliance only).
public record ToolInvocation(string ToolCallId, string ToolName, string McpServer, bool Mutating,
                             string? IdempotencyKey, int DurationMs, bool Success,
                             string? AuditBlobUri);   // large request/response bodies → audit Blob

/// Per-turn rollup emitted to App Insights with full correlation (§15.1).
public record TurnTelemetry(string ConversationId, string InstanceId, string TurnId,
                            string SessionId, string Oid,
                            int PromptTokens, int CompletionTokens,
                            string ApiEndpoint,                 // from assistant.usage event
                            CompactionEvent? Compaction,        // §4.6, if the SDK checkpointed this turn
                            IReadOnlyList<ToolInvocation> Tools);
```

### 4.6 Compaction &amp; checkpoints (SDK-managed; we mirror, we don't tune — `§11.5`)

The auto-compaction **threshold is exposed** at `createSession` as `infiniteSessions.backgroundCompactionThreshold` (CLI default **0.80**) and rarely needs changing; there is **no turn-count knob**. Other controls: enabling infinite sessions and the on-demand `session.rpc.compaction.compact()` (#488).

```csharp
/// Bound from configuration (§18). We do NOT implement compaction — the CLI does (~80% auto).
/// We only (a) enable persistent sessions so checkpoints survive + resume, and (b) optionally
/// compact proactively before a long park. The auto threshold (default 0.80) is settable; no turn-count knob.
public record CompactionPolicy
{
    public bool InfiniteSessionsEnabled { get; init; } = true;      // -> infiniteSessions.enabled (persist + resumable + checkpoints)
    public double BackgroundCompactionThreshold { get; init; } = 0.80; // -> infiniteSessions.backgroundCompactionThreshold (CLI default 0.80)
    public bool ProactiveCompactBeforePark { get; init; } = true;   // call session.Rpc.Compaction.Compact() before a long park (#488)
}

/// Projected from the SDK's session.compaction_start / session.compaction_complete events (#488).
/// CheckpointMirror itself is defined in §4.4.
public record CompactionEvent(string CheckpointId, string Title,
                              int? BeforeTokens, int? AfterTokens, DateTimeOffset At);
```

### 4.7 Turn envelope, fact extraction &amp; agent profile (closes the Tier-1 model-facing gaps)

One structured-output object is returned at the end of each turn — the **turn envelope** — carrying control directives, the facts to persist, and a fallback checkpoint summary. Directives, fact extraction, and the rehydration summary therefore all come from the same `sendAndWait` (no second model call by default).

```csharp
/// Returned by the model via SDK structured output (JSON); parsed by ParseTurnEnvelope (§11.6).
public record TurnEnvelope(
    string Assistant,                       // the user-facing reply text
    DirectiveBlock Directives,              // control flow for the orchestrator
    IReadOnlyList<MemoryFact> Facts,        // FACT EXTRACTION: typed facts to persist (§9.1.1)
    string CheckpointSummary);              // fallback rehydration summary if the SDK exposes none (§11.5)

public record DirectiveBlock(
    bool NeedsApproval, ApprovalRequest? Approval,
    string? HandoffTo, PayloadRef? HandoffPayload,   // v2 (durable hand-off; ignored in v1, §8.5)
    DateTimeOffset? FollowupAt, bool Terminal);

/// An agent's identity: system prompt + the MCP tools it may use + model + extraction policy.
public record AgentProfile(
    string Key,                             // -> customAgent.name  ("base" | "billing-specialist")
    string Description,                     // -> customAgent.description (drives runtime intent-matching)
    string SystemPrompt,                    // -> customAgent.prompt
    IReadOnlyList<string> AllowedTools,     // -> customAgent.tools  (least-privilege; null = all)
    IReadOnlyList<string> Skills,           // -> customAgent.skills (preloaded prompt modules)
    IReadOnlyDictionary<string,object>? McpServers, // -> customAgent.mcpServers (per-agent MCP)
    bool Infer,                             // -> customAgent.infer (runtime may auto-select)
    string Model,                           // e.g. gpt-4.1
    FactExtractionMode FactExtraction);

public enum FactExtractionMode { Inline, DedicatedPass }
//   Inline        = facts come from the turn envelope (default; no extra model call)
//   DedicatedPass = a separate structured-output extraction call after the turn (higher fidelity, +1 call)
```

### 4.8 Result/error envelope

```csharp
public record OpResult(bool Ok, string? ErrorCode, string? Detail);
```

### 4.9 Conversation store records (Cosmos — §14.7)

```csharp
public record ConversationSummary(string ConversationId, string OwnerOid, string? Title,
    string Status, DateTimeOffset CreatedAt, DateTimeOffset LastActivityAt, int TurnCount);  // Status ∈ { active, dormant, terminated }
public record MessageRecord(string Id, string ConversationId, int Index, string Role,
    PayloadRef Body, DateTimeOffset At);   // Role ∈ { user, assistant, system }; Id = "{turnId}-{role}"
public record Page<T>(IReadOnlyList<T> Items, string? Cursor);   // opaque continuation cursor
```

---

## 5. Public API Surface (client contract)

Base path `/api`. All routes require a valid Entra bearer token unless noted. Responses are JSON; streaming is via Web PubSub (`§13`).

| Method | Route | Body | Returns | Purpose |
|---|---|---|---|---|
| `POST` | `/conversations` | `{ }` | `201 { conversationId }` | Start a new conversation (orchestration). |
| `POST` | `/chat` | `{ conversationId, message, clientMsgId }` | `202 { conversationId, status:"delivered" }` | Send a user message → `RaiseEvent("user-message")`. |
| `POST` | `/conversations/{id}/steer` | `{ message }` | `202` | Redirect the in-flight turn → `RaiseEvent("steer")` → `session.Send(mode:"immediate")` (§11.11.1). |
| `POST` | `/conversations/{id}/cancel` | `{ scope?: "turn"\|"conversation" }` | `202` | Cancel the running turn (or terminate the conversation) → `RaiseEvent("cancel")` (§11.11.1). |
| `POST` | `/approvals/{approvalId}` | `{ token, approved, comment? }` | `200 OpResult` | Approver decision → `RaiseEvent("approval-{id}")`. |
| `GET` | `/conversations/{id}` | — | `200 { status, lastTurnSummary, awaiting }` | Snapshot from DTS instance metadata. |
| `GET` | `/conversations/{id}/negotiate` | — | `200 { url, accessToken }` | Web PubSub client access for token streaming (`§13.2`). |
| `GET` | `/conversations` | `?cursor&limit` | `200 { items, cursor? }` | List the caller's conversations, newest first (`§5.1`, Cosmos `§14.7`). |
| `GET` | `/conversations/{id}/messages` | `?cursor&limit` | `200 { messages, cursor? }` | Paginated transcript for display (`§5.1`). |
| `PATCH` | `/conversations/{id}` | `{ title }` | `200 OpResult` | Rename a conversation (`§5.1`). |
| `DELETE` | `/conversations/{id}` | `{ purge?: bool }` | `202 OpResult` | Delete (soft; `purge:true` → GDPR hard-purge) (`§5.1`, `§11.9`, Appendix C). |
| `POST` | `/link/github/start` | `{ }` | `200 { authorizeUrl, state }` | Begin GitHub OAuth web flow (`§7.1`). |
| `GET` | `/link/github/callback` | `?code&state` | `302` to app | Complete linking, store tokens (`§7.2`). |
| `GET` | `/link/github/status` | — | `200 { linked: bool, scopes }` | Whether the caller has a usable GitHub token. |
| `POST` | `/webhooks/{source}` | provider payload | `202 { received: true }` | **Not Entra-authenticated** — verified by HMAC signature (`§6.5`); wakes an orchestration via `RaiseEvent` (the external-webhook source in the architecture). |

> **Webhook ingress** (`POST /webhooks/{source}`) is the machine-to-machine callback plane described in `§6.5`. It is the only route that skips Entra auth; authenticity is established by signature + replay window instead.

**Conversation resume semantics (mitigates C7):** if `POST /chat` targets a `conversationId` whose instance is `Completed`/`Terminated` by TTL but a `ConversationStateEntity` still exists, the API transparently starts a **new** instance with the same logical conversation (new instance id linked via the entity's `ResumeChainId`) and replays the digest. The client keeps using the same conversation handle.

### 5.1 Conversation management (list / history / rename / delete)
Backed by the Cosmos conversation store (`§14.7`); every route is ownership-checked (`§6.2`).
- **`GET /conversations`** — lists the caller's conversations from the `conversations` container (single-partition by `ownerOid`), paginated via an opaque `cursor`, newest `lastActivityAt` first; returns `ConversationSummary` items (`§4.9`).
- **`GET /conversations/{id}/messages`** — paginated transcript from the `messages` container; large bodies resolve their `PayloadRef` to content on read (`§14.7`).
- **`PATCH /conversations/{id}`** — sets a human `title` (default derived from the first user message on the first `PersistTranscript`, `§10.8`).
- **`DELETE /conversations/{id}`** — idempotent + auditable: `Terminate` the instance (if live), delete the `ConversationStateEntity`, delete the CLI session + workspace (`§11.9`), delete the Cosmos conversation + message docs, and delete payload blobs. `{ purge:true }` escalates to the **GDPR hard-purge** (also audit blobs + App Insights, Appendix C / plan Phase 13c).
- **Continuation** needs no new route — it is just `POST /chat` on the same handle (resume semantics above).

---

## 6. Agent API Service (`Api`)

### 6.1 Hosting & DI
- ASP.NET Core minimal API on **.NET 10**, Container Apps (HTTP ingress, external).
- Register: `DurableTaskClient` (DTS endpoint + the shared `AzureCredential`, `§3.6`), `IPayloadStore`, `IBlobStore` (`§14.6`), `IWebPubSubPublisher`, `IConversationStore` + `ITranscriptStore` (Cosmos ownership/list + transcript, `§14.7`), `ISecretProvider` (`§14.5`), and typed `HttpClient`s via `IHttpClientFactory` with the standard resilience handler (`§14.4`).
- Managed Identity roles: `Durable Task Data Contributor` (start/raise), `Key Vault Secrets User` (linking), Web PubSub `Owner` (publish).

### 6.2 Authentication & authorization middleware
- **AuthN:** JWT bearer, authority = tenant Entra, **audience = API app registration**. Reject if `aud` mismatch, expired, or wrong tenant.
- **AuthZ:** extract `oid`. For `/chat`, `/conversations/{id}`, `/conversations/{id}/messages`, `/negotiate`, and `PATCH`/`DELETE /conversations/{id}` → verify `oid` owns `conversationId` via `IConversationStore` (the Cosmos `conversations` container keyed by `ownerOid`, `§14.7`). `GET /conversations` returns only the caller's own items. Return `403` otherwise.
- Approver authorization: `/approvals/{id}` validates a signed **approval token** (`§7.4`) — the approver need not own the conversation but must match `ApproverOid` encoded in the token.

### 6.3 Controllers (behavior)

**ConversationController.Start**
1. `oid` from token; `conversationId = "conv-"+guid`.
2. `IConversationStore.UpsertAsync({ conversationId, ownerOid, title: null, status: "active", createdAt, lastActivityAt: createdAt, turnCount: 0 })` (Cosmos `conversations`, `§14.7`).
3. `ScheduleNewOrchestrationInstanceAsync("AgentOrchestrator_"+Current, new AgentInput(conversationId, oid, Current), InstanceId=conversationId)`.
4. Return `201 { conversationId }`.

**ConversationController.Chat**
1. Validate ownership (`§6.2`).
2. `GetInstanceAsync(conversationId)`; if missing/terminal → resume path (`§5`) else continue.
3. `RaiseEventAsync(conversationId, "user-message", new UserMessage(message, clientMsgId, now))`.
4. Return `202`. **Do not block** on the turn (answer arrives via stream).

**ApprovalController.Decide**
1. Decode + verify approval token → `(conversationId, approvalId, approverOid)`.
2. Verify caller `oid == approverOid`.
3. `RaiseEventAsync(conversationId, $"approval-{approvalId}", new ApprovalDecision(approved, oid, comment, now))`.
4. Return `200 OpResult(true)`.

**Race handling:** `clientMsgId` is forwarded into the event; the orchestrator dedupes (`§8.4`). The API is stateless on this.

### 6.4 Streaming negotiate
`GET /conversations/{id}/negotiate` → verify ownership → return a Web PubSub client access URL scoped to group `conv:{conversationId}` (`§13.2`).

### 6.5 Webhook ingress (external event sources — closes the architecture/spec gap)
The architecture admits **external webhook sources** that wake orchestrations; `POST /api/webhooks/{source}` (`§5`) is how they arrive.

- **No Entra auth.** This is a machine-to-machine callback, not a user request; it is deliberately excluded from the `§6.2` bearer middleware.
- **Authenticity.** Verify an **HMAC signature** header against the per-source signing secret from `ISecretProvider` (`webhook-sign-{source}`, `§14.5`), plus a **timestamp/nonce window** (`Webhook__SignatureToleranceSeconds`, default ±5 min) to blunt replay. On mismatch return `401` with no detail.
- **Dedupe.** The provider-supplied delivery id gates re-delivery through `IdempotencyEntity` (`§9.3`) — at-least-once webhooks never double-wake a turn (`C2`).
- **Mapping.** Resolve the target `conversationId` from the payload/route (or a subscription table), then `RaiseEventAsync(conversationId, eventName, mappedPayload)` — reusing the same durable event plane as `/chat` (`§6.3`). Unknown/terminal conversations follow the resume path (`§5`).
- **Fast-ack.** Return `202` immediately after signature + dedupe; all real work is durable — never block the provider.
- **Least privilege.** Ingress only; any outbound callback the handler makes uses a typed client (`§14.4`).

---

## 7. GitHub Linking & Token Lifecycle (`Linking`) — mitigates C5

### 7.1 Start (`POST /link/github/start`)
1. `state = sign({ oid, nonce, exp:+10m })` (HMAC with a Key Vault key).
2. Build GitHub authorize URL: `client_id`, `redirect_uri`, `scope` (least set needed for Copilot + tools), `state`, PKCE `code_challenge` (store verifier server-side keyed by `state`).
3. Return `{ authorizeUrl, state }`.

### 7.2 Callback (`GET /link/github/callback?code&state`)
1. Verify `state` signature + expiry; recover `oid` and PKCE verifier.
2. Exchange `code` + verifier at GitHub token endpoint → `{ access_token, refresh_token, expires_in }`.
3. Persist to Key Vault (`§14.1`): `gh-token-{oid}`, `gh-refresh-{oid}`, `gh-exp-{oid}`, tagged `linkedAt`.
4. `302` back to the app's "linked" page.

### 7.3 Token retrieval & refresh (used by `RunAgentTurn`, `§10.1`)
`ITokenBroker.GetUsableTokenAsync(oid)`:
1. Read `gh-exp-{oid}`. If `> now + 2m` → return cached `gh-token-{oid}`.
2. Else acquire the **token lease** via `TokenLeaseEntity[oid]` (`§9.2`) to serialize refresh.
3. Inside the lease: re-check expiry (double-checked), refresh at GitHub using `gh-refresh-{oid}`, write new secrets, release lease, return token.
4. On refresh failure with hard `invalid_grant` → throw `ReLinkRequiredException` (surfaces as a terminal "re-link" turn).

### 7.4 Approval token format
`base64url(payload).hmac` where `payload = { conversationId, approvalId, approverOid, exp }`. Signed with a Key Vault HMAC key. Embedded in the Teams card / email action URL by `NotifyApprover` (`§10.2`).

**Security rules:** raw GitHub tokens are **never** placed in orchestrator inputs, activity inputs (only `oid` is passed), `customStatus`, entity state, or logs (`§17 C10`).

---

## 8. Durable Orchestrators (`Worker/Orchestrators`) — mitigates C1

### 8.1 Versioning strategy
- Orchestrator types are version-suffixed: `AgentOrchestrator_v1`. (`SpecialistOrchestrator` is **v2/deferred** — §8.5.)
- `OrchestratorVersions.Current = "v1"` lives in `Contracts`. The API starts `"AgentOrchestrator_" + Current` and stamps `AgentInput.PinnedVersion`.
- **Shared base (`BaseOrchestrator`).** Concrete versions inherit an abstract `BaseOrchestrator` that holds **only pure, deterministic helpers** — no durable calls:
  ```csharp
  public abstract class BaseOrchestrator : TaskOrchestrator<AgentInput, object?>
  {
      protected static EntityInstanceId StateId(AgentInput i) => new(nameof(ConversationStateEntity), i.ConversationId);
      protected static TurnRequest BuildTurnRequest(AgentInput i, string turnId, string prompt, ConversationDigest d) => /* pure */ ...;
      protected static PayloadRef PackInline(string s) => /* pure */ ...;
      protected static PayloadRef PackDigest(ConversationDigest d) => /* pure */ ...;
      // NO RunAsync / HandleApproval / SeedFollowupTurn here — anything that SCHEDULES a durable op
      // (CallActivity / WaitForExternalEvent / CreateTimer) lives in the concrete version.
  }
  public sealed class AgentOrchestrator_v1 : BaseOrchestrator { /* the frozen §8.2 loop */ }
  ```
- **Rule (C1) — why the durable sequence is NOT in the base.** A running instance replays its recorded history on every wake; if the **sequence** of scheduled durable operations changes, replay fails. So the version-sensitive code — `RunAsync`, `HandleApproval`, `SeedFollowupTurn` (§8.2/§8.4) — lives in the **concrete** `AgentOrchestrator_vN` and is **frozen** once any instance is live: never reorder/insert/remove a `CallActivity`/`WaitForExternalEvent`/`CreateTimer`. New behavior ships as a **new** concrete type `AgentOrchestrator_v2 : BaseOrchestrator`; only new conversations get `Current = "v2"`. Both stay registered until v1 drains (`§8.3`). Putting the durable sequence in the shared base would let one edit break every version's in-flight instances — the base is therefore limited to pure helpers that only *compute values*.

### 8.2 AgentOrchestrator_v1 (deterministic)
`AgentOrchestrator_v1 : BaseOrchestrator` (§8.1) — the concrete, version-pinned type. This `RunAsync` call sequence is **frozen** once any instance is live; the base supplies only pure helpers (`StateId`, `BuildTurnRequest`, `PackInline`/`PackDigest`).
```csharp
public override async Task<object?> RunAsync(TaskOrchestrationContext ctx, AgentInput input)
{
    var stateId = StateId(input);   // BaseOrchestrator helper (§8.1): new EntityInstanceId(nameof(ConversationStateEntity), input.ConversationId)

    while (true)
    {
        // TTL guard (C7): a 14-day timer races the next message.
        var msgTask = ctx.WaitForExternalEvent<UserMessage>("user-message");
        var ttlTask = ctx.CreateTimer(ctx.CurrentUtcDateTime.AddDays(14), CancellationToken.None);
        if (await Task.WhenAny(msgTask, ttlTask) == ttlTask)
        {
            await ctx.Entities.CallEntityAsync(stateId, "MarkDormant");   // retain digest, end instance
            return null;                                                   // autopurge reclaims it
        }
        var msg = msgTask.Result;

        if (await ctx.Entities.CallEntityAsync<bool>(stateId, "IsDuplicate", msg.ClientMsgId))
            continue;                                                      // C2/double-submit

        var idx = await ctx.Entities.CallEntityAsync<int>(stateId, "NextTurnIndex");
        var turnId = $"turn-{input.ConversationId}-{idx}";
        var digest = await ctx.Entities.CallEntityAsync<ConversationDigest>(stateId, "GetDigest");

        var req = new TurnRequest(input.OwnerOid, input.ConversationId, turnId, input.Persona,
                                  Prompt: PackInline(msg.Text), MemoryDigest: PackDigest(digest),
                                  IdempotencyKey: $"ik-{turnId}-runturn");

        var turn = await ctx.CallActivityAsync<TurnResult>("RunAgentTurn", req, StdRetry.Copilot);

        ctx.SetCustomStatus(new { turnId, summary = turn.Summary, awaiting = "user" });   // D6 milestone
        await ctx.Entities.CallEntityAsync(stateId, "AppendTurn", new AppendArgs(turnId, idx, msg, turn));
        await ctx.CallActivityAsync("PersistTranscript", new TranscriptArgs(input.ConversationId, input.OwnerOid, turnId, idx, msg, turn), StdRetry.ReadOnly);  // §10.8 → Cosmos (§14.7)
        if (turn.CheckpointId is not null) await ctx.Entities.CallEntityAsync(stateId, "RecordCheckpoint", new CheckpointMirror(turn.CheckpointId, turn.CheckpointTitle ?? "", turn.CheckpointSummary ?? "", ctx.CurrentUtcDateTime));  // F2 (§9.1.1)

        if (turn.NeedsApproval)        await HandleApproval(ctx, input, turn);     // §8.4
        // v1: in-turn multi-agent is handled natively by customAgents (§11.8); durable hand-off (turn.HandoffTo) is v2 (§8.5)
        if (turn.FollowupAt is { } at)  await ctx.CreateTimer(at, CancellationToken.None);
        if (turn.Terminal) break;
    }
    return null;
}
```
**Determinism rules (enforced in tests, `§21.2`):** no `DateTime.UtcNow` → `ctx.CurrentUtcDateTime`; no `Guid.NewGuid()` → `ctx.NewGuid()`; no I/O; no `Task.Delay` → `ctx.CreateTimer`; no env/config reads. All such work is in activities/entities.

### 8.3 SLA / drain bounding
The TTL timer (`§8.2`) and per-approval SLA timer (`§8.4`) guarantee every instance terminates within a bounded window, so old orchestrator versions drain and can be retired.

### 8.4 Approval gate (durable HITL; mitigates C2 + C10)

**The wait lives in the orchestrator, never in a hook.** A hook/permission handler runs inside the `RunAgentTurn` **activity**, which has no orchestration context — `WaitForExternalEvent` is **orchestrator-only**. And holding a session open for a days-long decision would hit the 30-min idle eviction and is not crash-durable. So a high-impact tool is **captured and the turn ends**; the orchestrator does the durable wait; the tool runs *after* approval.

**Capture (in the activity, §11.11):** `RunAgentTurn` subscribes to the SDK **`permission.requested`** event. For a high-impact tool it records the **exact** `{ toolCallId, kind, toolName, args }`, calls **`session.respondToPermission(requestId, "deny")`** to release the session (turn ends, session goes idle), and returns a precise `ApprovalRequest` in `TurnResult` — more reliable than trusting the model's self-reported directive.

**Wait + execute (in the orchestrator):**
```csharp
async Task HandleApproval(TaskOrchestrationContext ctx, AgentInput input, TurnResult turn)
{
    var ar = turn.ApprovalRequest!;   // carries the captured toolName + args (§11.11)
    await ctx.CallActivityAsync("NotifyApprover", new NotifyArgs(input.ConversationId, ar), StdRetry.Notify);
    ctx.SetCustomStatus(new { awaiting = "approval", approvalId = ar.ApprovalId });

    var sla = ctx.CreateTimer(ar.RequestedAt + ar.Sla, CancellationToken.None);
    var dec = ctx.WaitForExternalEvent<ApprovalDecision>($"approval-{ar.ApprovalId}");   // durable; days OK
    if (await Task.WhenAny(dec, sla) == sla) return;                      // escalate/auto-reject

    if (!dec.Result.Approved) { await SeedFollowupTurn(ctx, input, $"The requested action was rejected: {ar.Summary}."); return; }

    var result = await ctx.CallActivityAsync<string>("ExecuteApprovedAction",
        new ExecArgs(ar.ToolName, ar.Args, $"ik-{ar.ApprovalId}-exec"), StdRetry.Mutating);  // C0: out-of-session execution (see below)
    // C0: re-enter the agent loop so the model SEES the result — synthesize a follow-up turn (not a real user message).
    await SeedFollowupTurn(ctx, input, $"[approved-action-result] {ar.ToolName} completed: {result}");
}
```

**C0 — out-of-session tool execution.** Because the high-impact tool was **denied in the session**, it never ran inside the agent loop. `ExecuteApprovedAction` therefore invokes it **directly** via a worker-side **`IToolInvoker`** (a thin MCP/HTTP client to the same tool backend the MCP server fronts — *not* the Copilot session). `IToolInvoker.InvokeAsync(toolName, args, idempotencyKey)` is registered in the Worker DI, calls the MCP server (or the underlying API) with the idempotency key (C2), and returns the result. This keeps the durable invariant (DTS executes the tool; the model never does for high-impact actions).

**C0 — result re-entry.** The orchestrator must feed the result back so the model can continue:
```csharp
async Task SeedFollowupTurn(TaskOrchestrationContext ctx, AgentInput input, string seedText)
{
    // A SYSTEM-originated turn (not a user message): runs RunAgentTurn with the seed as the prompt,
    // so the model incorporates the approved-action result and produces the next assistant reply.
    var idx = await ctx.Entities.CallEntityAsync<int>(stateId(input), "NextTurnIndex");
    var turnId = $"turn-{input.ConversationId}-{idx}";
    var digest = await ctx.Entities.CallEntityAsync<ConversationDigest>(stateId(input), "GetDigest");
    var req = new TurnRequest(input.OwnerOid, input.ConversationId, turnId, input.Persona,
                              Prompt: PackInline(seedText), MemoryDigest: PackDigest(digest),
                              IdempotencyKey: $"ik-{turnId}-runturn");
    var turn = await ctx.CallActivityAsync<TurnResult>("RunAgentTurn", req, StdRetry.Copilot);
    ctx.SetCustomStatus(new { turnId, summary = turn.Summary, awaiting = "user" });
    await ctx.Entities.CallEntityAsync(stateId(input), "AppendTurn", new AppendArgs(turnId, idx, SystemMsg(seedText), turn));
    await ctx.CallActivityAsync("PersistTranscript", new TranscriptArgs(input.ConversationId, input.OwnerOid, turnId, idx, SystemMsg(seedText), turn), StdRetry.ReadOnly);  // §10.8 → Cosmos (§14.7)
}
```
`SeedFollowupTurn` runs a full agent turn seeded by the action result (or rejection), so the conversation continues coherently without waiting for the user to prompt again.

**Short interactive HITL (seconds–minutes, user watching):** do **not** involve DTS. The activity forwards `permission.requested` over the streaming channel (§13) and resolves it in-session via `session.respondToPermission(requestId, decision)` once the user clicks. Use this only for confirmations bounded well under the idle timeout; anything longer takes the durable path above.

### 8.5 Hand-off (durable multi-agent) — **deferred to v2**

**v1 scope:** multi-agent is satisfied **in-turn** by native Custom Agents (§11.8) — the runtime auto-delegates to a sub-agent (researcher→editor, triage→specialist) within a single `sendAndWait`, with `subagent.*` events feeding the trace (§15.6). v1 needs **no** `SpecialistOrchestrator`, no `handoffTo` directive, and no specialist memory.

**v2 (deferred):** a *durable* hand-off — a delegated sub-task that must survive across turns/approvals/weeks **independently of the parent** — is implemented as a DTS sub-orchestration:
```csharp
// v2 only — do not implement in v1
async Task HandleHandoff(ctx, input, turn, stateId)
{
    var sub = await ctx.CallSubOrchestratorAsync<TurnResult>(
        $"SpecialistOrchestrator_{input.PinnedVersion}",
        new SpecialistInput(input.ConversationId, turn.HandoffTo!, turn.HandoffPayload, input.OwnerOid));
    await ctx.Entities.CallEntityAsync(stateId, "AppendHandoff", sub);
}
```
`SpecialistOrchestrator` (v2, also `: BaseOrchestrator`) would run the same loop shape with its own `sessionId = agent-{conversationId}-spec-{persona}`, its own MCP subset, and its own replay history — but it also requires **specialist conversation memory** (its own digest/rehydration), an open v2 item. Adding it later is non-breaking (D1 side-by-side versioning). **Build it in v1 only if** a concrete use case needs a hand-off target to wait on a human/long process on its own.


## 9. Durable Entities (`Worker/Entities`)

### 9.1 ConversationStateEntity (mitigates C3, C7; mirrors SDK checkpoints — tool responses NOT stored here)
State: `{ List<TurnRecord> Turns; List<MemoryFact> Facts; CheckpointMirror? Checkpoint; BoundedSet<string> SeenClientMsgIds; int NextIndex; bool Dormant; string? ResumeChainId; }`  // SeenClientMsgIds = ring of last ~200 (bounded; never grows unbounded)

| Op | Behavior |
|---|---|
| `NextTurnIndex()` | return + increment `NextIndex`. |
| `IsDuplicate(clientMsgId)` | true if seen; else add, return false. |
| `GetDigest()` | `ConversationDigest`: the last `Checkpoint` mirror + full `Facts` + a few `RecentTurns` for continuity. Used only to re-prime an evicted session (`§11.3`). |
| `AppendTurn(args)` | add `TurnRecord` + the `MemoryFact`s extracted by the turn envelope (`§11.6`), taken from `TurnResult.Facts`. **No tool responses** (audit-only, `§15.4`). |
| `RecordCheckpoint(mirror)` | store the latest `CheckpointMirror` (read from the CLI session workspace `checkpoints/`, `§11.5`). Called **only when a new checkpoint appeared** this turn (i.e. the CLI compacted, ~80%) — not every turn. Replaces the prior checkpoint. |
| `AppendHandoff(sub)` | (**v2**, §8.5) record `MemoryFact(kind:"decision")` summarizing a durable hand-off. Not used in v1. |
| `MarkDormant()` | set `Dormant=true`, retain digest for resume. |

**No independent compaction here (F2):** compaction is SDK-primary. This entity only *mirrors* the SDK's checkpoint summary; it never folds or summarizes on its own. Serialized state stays small (well under the 800 KB limit) — a summary + facts + a few recent turns, never full history and never tool bodies.

#### 9.1.1 What `RecordCheckpoint` vs `AppendTurn` actually store

The two writes persist **different shapes for different jobs** — a lossy SDK summary vs exact structured records. They are complementary; rehydration uses both.

**`RecordCheckpoint(mirror)` — the SDK's compacted summary (single latest; replaced each call).**
```csharp
public record CheckpointMirror(
    string CheckpointId,   // the CLI checkpoint id (one per compaction)
    string Title,          // the checkpoint's title (the CLI numbers + titles each)
    string SdkSummary,     // the CLI's compaction summary, read from the session workspace
    DateTimeOffset At);
```
```json
{ "checkpointId": "ckpt-7f3a",
  "sdkSummary": "User asked to summarize open Sev-2 Payments incidents and draft an exec note. Three open Sev-2: INC-4471 (gateway timeouts), INC-4472 (checkout latency), INC-4473 (failed settlements). A draft status note was created. Awaiting the user's next instruction.",
  "at": "2026-06-17T12:00:04.1Z" }
```
- It is the SDK's *own* compacted view (compaction is SDK-primary, §11.5) — copied down so the durable store never diverges from the live session ("mirror").
- **Replaces** the prior value (only the latest checkpoint matters for rehydration) → stays tiny.
- Feeds the `[Checkpoint]` block of the prime prompt — the bulk of restored context on a cold start.

**`AppendTurn(args)` — the structured per-turn record + extracted facts (appends + merges).**
```csharp
public record TurnRecord(string TurnId, int Index,
    string UserText, string AssistantText, DateTimeOffset At,
    IReadOnlyList<MemoryFact> FactsExtracted);
public record MemoryFact(string Kind, string Key, string Value);
//   Kind in { entity, decision, openTask, resourceId, preference }
```
```json
{ "turnId": "turn-conv-8842a1-1", "index": 1,
  "userText": "Summarize the open Sev-2 incidents for Payments and draft a status note",
  "assistantText": "Found 3 open Sev-2 incidents for Payments... I've drafted a status note.",
  "at": "2026-06-17T12:00:04.1Z",
  "factsExtracted": [
    { "kind": "entity",     "key": "service",        "value": "Payments" },
    { "kind": "entity",     "key": "incident",       "value": "INC-4471 gateway timeouts" },
    { "kind": "decision",   "key": "severityFilter", "value": "Sev-2 only" },
    { "kind": "resourceId", "key": "draftMessageId", "value": "AAMkAGI2..." },
    { "kind": "openTask",   "key": "followup",       "value": "send the draft after user confirms" }
  ] }
```
- Adds the `TurnRecord` to `Turns` (trimmed to the last N — older turns fall off, already covered by the SDK summary) and **merges** `FactsExtracted` into the entity-wide `Facts` (accumulates, survives compaction).
- Feeds the `[Facts]` block (full typed fact store) and the `[Recent]` block (last N verbatim turns).

**Side by side**

| | `RecordCheckpoint` | `AppendTurn` |
|---|---|---|
| Stores | one `CheckpointMirror` (SDK summary) | a `TurnRecord` + merges `MemoryFact`s |
| Origin | the SDK's compaction output | the activity (verbatim text + fact extraction) |
| Cardinality | **replaces** (latest only) | **appends** (turns trimmed; facts accumulate) |
| Fidelity | lossy prose summary | exact text (recent) + structured facts (all) |
| Called by | `RunAgentTurn` when the SDK checkpoints | the orchestrator after the turn |
| Prime block | `[Checkpoint]` | `[Facts]` and `[Recent]` |

The checkpoint is *broad but lossy*; the facts are *narrow but exact* (incident IDs, the draft message id, the Sev-2 filter) — a prose summary might blur those, so they are kept verbatim as typed facts. `GetDigest()` returns all three (`Checkpoint` + `Facts` + `RecentTurns`) → assembled into `[Checkpoint]+[Facts]+[Recent]+[User]` on the cold path (§11.3).

**Never stored by either:** tool request/response bodies (App Insights only, §15.4), full older transcript (folded into `CheckpointMirror.SdkSummary` for *rehydration*; the complete verbatim transcript for *display* lives in the Cosmos conversation store, §14.7), secrets/tokens (only `oid` crosses boundaries, §7.3).


### 9.2 TokenLeaseEntity (mitigates C5)
Single-threaded per `oid`. `Acquire()` → true if free (mark held); `Release()`. Auto-expire stale lease after 60s. Used by `ITokenBroker` so concurrent same-user turns serialize refresh.

### 9.3 IdempotencyEntity (mitigates C2)
Keyed by `idempotencyKey`. `TryBegin(key)` → `Started | AlreadyDone(resultRef)`; `Complete(key, resultRef)`. Mutating activities + `RunAgentTurn` consult it; if `AlreadyDone`, return the stored result rather than re-execute. Large results stored as `PayloadRef`.

### 9.4 ApprovalRegistryEntity (optional, multi-approver)
Keyed by `approvalId`. Tracks `{ required, received[], decision }`; raises a single `approval-{id}` event once quorum is met.

---

## 10. Activities (`Worker/Activities`)

### 10.1 RunAgentTurn — the only Copilot caller (mitigates C2,C3,C4,C5,C6,C8,C9; implements F1,F2)
```
In: TurnRequest   Out: TurnResult
1.  IdempotencyEntity.TryBegin(req.IdempotencyKey); if AlreadyDone -> return stored.   // C2
2.  token = ITokenBroker.GetUsableTokenAsync(req.Oid).                                // C5 (never logged)
3.  digest = Unpack(req.MemoryDigest); prompt = Unpack(req.Prompt).                   // C4
4.  client = ICopilotClientFactory.For(req.ConversationId, token).                    // C8 affinity
5.  Configure SDK TelemetryConfig (OTel + assistant.usage) and CompactionPolicy
    (InfiniteSessionsEnabled) on the session; attach CopilotTelemetryListener (also subscribes to
    session.compaction_start/complete and the tool-call lifecycle).                       // F1,F2
5a. Register session Hooks: onPreToolUse (allow-list + deny high-impact -> durable approval),
    onPostToolUse (redact + audit), onUserPromptSubmitted (input guards), onError*.         // §11.11 (C10,Tier-3)
6.  profile = Profiles[req.Persona] (default "base"); sessionId = "agent-"+req.ConversationId;
    try Resume; on miss -> Create(systemPrompt = profile.SystemPrompt + envelopeInstruction,
    customAgents = Profiles.Values, agent = req.Persona, hooks = sessionHooks)            // §11.8/§11.11
    + prime from checkpoint mirror + facts via onSessionStart additionalContext (§11.3).  // C3
7.  Subscribe SDK streaming callback -> publish tokens to Web PubSub group conv:{id}. // C6
8.  response = session.SendAndWaitAsync(prompt).        // inner agent loop runs here
       |- listener captures every tool call as ToolInvocation; large bodies -> AUDIT Blob.  // F1 (audit-only)
9.  envelope = ParseTurnEnvelope(response).            // directives + facts + checkpointSummary (§11.6)
9a. facts = envelope.Facts.                            // FACT EXTRACTION (Inline default, §11.6)
9b. newCkpt = listener.CompactionThisTurn;  // set iff a session.compaction_complete fired this turn (§11.5)
10. Emit ToolInvocation trace + TurnTelemetry (tokens, apiEndpoint, CompactionEvent, correlation ids)
    to the OBSERVABILITY STORE via EmitTelemetry. Tool responses are NOT written to memory.  // C9,F1
11. (Entity writes happen in the orchestrator, §8.2: AppendTurn(facts) + RecordCheckpoint(checkpointSummary).)  // F2,C3
12. Build TurnResult: Pack(envelope.Assistant) + envelope.Directives + Facts=facts + newCkpt?.{CheckpointId,Title,SdkSummary as CheckpointSummary}.  // C3,C4
13. IdempotencyEntity.Complete(req.IdempotencyKey, result).
14. return TurnResult.
On GitHub 401 at step 8: refresh once (§7.3), retry SendAndWait in-attempt; still 401 -> ReLinkRequired terminal turn.
```
**Trace propagation (§15.5):** `RunAgentTurn` runs inside the DurableTask `activity:RunAgentTurn` span; flow `Activity.Current` (W3C `traceparent`) into the Copilot SDK so its model + tool spans nest under that activity span in **one** distributed trace. Return `TraceId` + a compact `ToolSummary` (names/counts/durations — metadata only) in `TurnResult` so the orchestrator can publish them via `customStatus` for the DTS dashboard.

**Invariant:** tool responses leave the activity only as telemetry to the observability store — never into orchestrator inputs, `customStatus`, or entity state. (Only trace **ids** and tool **metadata** reach `customStatus`, never tool bodies.)

### 10.2 NotifyApprover
`NotifyArgs(conversationId, ApprovalRequest)` → build approval token (`§7.4`), render Teams Adaptive Card and/or actionable email with Approve/Reject deep links to `/approvals/{id}`. Outbound delivery goes through a **typed, resilient `HttpClient`** (`§14.4`). At-least-once; safe to retry (decision endpoint idempotent on `approvalId`).

### 10.3 ExecuteApprovedAction (mutating; mitigates C2)
`ExecArgs(toolName, args, idempotencyKey)` → `IdempotencyEntity.TryBegin`; execute the **captured tool call** (`toolName`+`args` from `permission.requested`, §8.4) via the MCP/tool backend **passing the idempotency key downstream**; `Complete`; return the result for the next-turn seed. Safe under at-least-once.

### 10.4 PersistArtifact
Wraps `IPayloadStore.Pack` for large mid-turn content; returns `PayloadRef` (C4).

### 10.5 RefreshGitHubToken
Thin activity over `ITokenBroker` refresh — benefits from Durable retry + observability; idempotent via the token lease.

### 10.6 EmitTelemetry
Sends `TurnTelemetry` as an App Insights custom event with correlation dimensions (`§15`). Never called from the orchestrator.

### 10.7 IToolInvoker (out-of-session execution for approved actions — C0)
`ExecuteApprovedAction` (§10.3) does **not** run the tool through the Copilot session (it was denied there, §8.4). It calls a worker-side **`IToolInvoker.InvokeAsync(toolName, args, idempotencyKey)`** — a thin **typed, resilient `HttpClient`** (`§14.4`) to the same MCP server / backend API the tool fronts — passing the idempotency key downstream as an `Idempotency-Key` header (C2). This is the one place the worker invokes a tool directly; it exists solely for durable post-approval execution and is **not** exposed to the model.

### 10.8 PersistTranscript (conversation message store — §14.7)
`TranscriptArgs(conversationId, ownerOid, turnId, index, UserMessage, TurnResult)` → write the turn to the Cosmos **conversation store**: `ITranscriptStore.AppendAsync` one `MessageRecord` per role (user + assistant), `Id = "{turnId}-{role}"` so at-least-once retries **upsert** idempotently (C2); then `IConversationStore.UpsertAsync` updates the conversation doc's `lastActivityAt`/`turnCount` (and `Title` if unset — derived from the first user message). Large message text over `Payload__InlineMaxBytes` is stored as a `PayloadRef` pointer to Blob (Cosmos 2 MB item cap, `§14.7`). **Tool bodies are never written here** (audit-only, `§15.4`). Called by the orchestrator after `AppendTurn` (`§8.2`); read-only/transient retry class.

---

## 11. Copilot CLI Integration (`Worker/Copilot`) — mitigates C8, C3

### 11.1 Topology
- Copilot CLI runs as a **headless internal service** in Container Apps: `copilot --headless --host 0.0.0.0 --port 4321`.
- **≥2 replicas** behind an internal load balancer; reachable only on the VNet (no SDK↔CLI auth — keep it private).
- Session state persisted on **Azure Files** mounted at `/root/.copilot/session-state` so any replica can resume.
- Build a custom image from GitHub releases (no official image); pin `COPILOT_VERSION`.

### 11.2 ICopilotClientFactory (affinity — mitigates C8)
```csharp
public interface ICopilotClientFactory { CopilotClient For(string conversationId); }  // one mode:"empty" client per replica
```
- **Connection:** `RuntimeConnection.ForUri(host:port)` (current API; not legacy `cliUrl`). With **shared Azure Files** session state, *any* replica can resume *any* session (scaling.md: shared storage), so routing is correctness-safe regardless of which replica is hit. A per-`conversationId` **affinity** (consistent hash) is applied only as a **warm-cache optimization** to land on the replica already holding the live session — not required for correctness.
- **Multi-tenancy (official pattern, §11.9):** construct the client with **`mode: "empty"`** (no ambient logged-in user); pass the **per-user `gitHubToken`** and **per-session `availableTools`** (= `profile.AllowedTools`, §11.8) on **`CreateSession`**, not on the client. One shared `mode:"empty"` client per replica serves all users; isolation is per session.

### 11.3 Session manager & digest priming (mitigates C3; primes from the SDK checkpoint mirror)
```
sessionId = "agent-" + conversationId
try   session = client.ResumeSessionAsync(sessionId)
catch session = client.CreateSessionAsync(new SessionConfig {                                // evicted/new
    SessionId = sessionId, Model = profile.Model, GitHubToken = token,
    AvailableTools = profile.AllowedTools, SystemPrompt = profile.SystemPrompt,             // §11.8 least-privilege
    InfiniteSessions = new { Enabled = true, BackgroundCompactionThreshold = 0.80 },        // §4.6 (persist + auto-compact)
    Telemetry = telemetryConfig })
if session.IsNew && digest not empty:
    primePrompt =
       "[Checkpoint]\n" + digest.Checkpoint?.SdkSummary +   // the SDK's last compacted summary
       "\n[Facts]\n"    + render(digest.Facts) +
       "\n[Recent]\n"   + render(digest.RecentTurns) +
       "\n[User]\n"     + userPrompt
else primePrompt = userPrompt
```
Re-attach the same MCP tool set on creation so the model can re-fetch context rather than rely on memory. The prime prompt is the **SDK's own checkpoint summary** plus durable facts — **tool-response bodies are not re-injected** (they are audit-only, `§15.4`). If the model needs a prior tool result, it re-invokes the tool.

### 11.4 Telemetry config (SDK `TelemetryConfig` — implements F1, audit-only)
- Construct every session/client with the SDK's `TelemetryConfig` enabling **OpenTelemetry** instrumentation and **trace-context propagation**, wired to the same OTLP/App Insights exporter as the rest of the worker (`§15.2`).
- Subscribe to the SDK streaming events: `assistant.usage` (capture `apiEndpoint`, prompt/completion tokens) and the **tool-call lifecycle** events (tool start/end with name, args, result, duration, success).
- For each tool call, the `CopilotTelemetryListener`:
  1. Builds a `ToolInvocation` (`§4.5`).
  2. **Span/metadata only.** Body capture + redaction is owned by the **`onPostToolUse` hook** (§11.11), which has the result and can `modifiedResult`-redact it before it writes to the **audit Blob** and sets `AuditBlobUri`. The TelemetryConfig listener records the span + `ToolInvocation` metadata, not bodies.
  3. Emits the `ToolInvocation` to the **observability store only** (App Insights span/event). **It is never written to `ConversationStateEntity` and never re-injected into context.**
- The listener runs **inside the activity**, observing the SDK only — it never feeds tool calls back to DTS (invariant preserved).

### 11.5 Compaction &amp; checkpoints (SDK-managed — implements F2)
- **The CLI owns compaction.** It compacts automatically at the `infiniteSessions.backgroundCompactionThreshold` (default **0.80** = ~80%) of the context window (background, ~20% buffer; brief pause near ~95%)
- **Checkpoints are the compaction output.** Each compaction (auto, or manual `/compact`) writes a numbered, titled checkpoint file to the session **workspace** (`CopilotSession.WorkspacePath/checkpoints/`), available when **infinite sessions** are enabled (`Compaction__InfiniteSessionsEnabled`, §18).
- **We mirror the latest checkpoint into the durable entity.** The `CopilotTelemetryListener` subscribes to the SDK's **`session.compaction_complete`** event (and `session.compaction_start`); when one fires during a turn, `RunAgentTurn` reads the produced checkpoint into a `CheckpointMirror` (§4.4) and returns it in `TurnResult`; the orchestrator then calls `RecordCheckpoint` (§9.1). **Most turns produce no compaction** (it fires near ~80%) — between checkpoints the durable `RecentTurns` from `AppendTurn` carry the delta. (Reading the workspace `checkpoints/` file is the fallback if the event is unavailable.)
- **Proactive compaction (optional).** Before parking on a long approval/hand-off, `ProactiveCompactBeforePark` calls **`session.Rpc.Compaction.Compact()`** (the on-demand trigger added in copilot-sdk #488; equivalent to `/compact`)
- **Telemetry.** The `session.compaction_start`/`session.compaction_complete` events are projected to a `CompactionEvent` (§4.6) so context growth is observable (§15.3 alerts). Before/after token counts are included only if the events expose them.

### 11.6 Turn envelope: directives, fact extraction &amp; checkpoint summary (structured output)
At the end of each turn the model returns a **turn envelope** (`§4.7`) via the SDK's structured-output feature — a single JSON object. `ParseTurnEnvelope(response)` maps it to `TurnEnvelope`.

**JSON schema (the model is constrained to this):**
```json
{
  "type": "object",
  "required": ["assistant", "directives", "facts", "checkpointSummary"],
  "properties": {
    "assistant": { "type": "string" },
    "directives": {
      "type": "object", "required": ["terminal"],
      "properties": {
        "needsApproval": { "type": "boolean" },
        "approval": { "type": "object", "properties": {
          "action": {"type":"string"}, "summary": {"type":"string"},
          "approverOid": {"type":"string"}, "slaHours": {"type":"integer"} } },
        "handoffTo": { "type": ["string","null"] },
        "followupAt": { "type": ["string","null"], "format": "date-time" },
        "terminal": { "type": "boolean" }
      }
    },
    "facts": { "type": "array", "items": {
      "type": "object", "required": ["kind","key","value"],
      "properties": {
        "kind": { "enum": ["entity","decision","openTask","resourceId","preference"] },
        "key": { "type": "string" }, "value": { "type": "string" } } } },
    "checkpointSummary": { "type": "string", "maxLength": 4000 }
  }
}
```

**System-prompt instruction (appended to every `AgentProfile.SystemPrompt`):**
> "End every turn by emitting the turn-envelope JSON. Put your user-facing reply in `assistant`. In `facts`, record durable facts a later turn would need — entities, decisions, open tasks, and resource IDs you created (e.g. a draft message id) — never secrets or tool-response bodies. In `checkpointSummary`, write a concise running summary of the conversation so far (≤4000 chars)."

**Fact extraction (Tier-1).** With `FactExtractionMode.Inline` (default) the `facts[]` array **is** the extraction — no extra model call; `RunAgentTurn` reads `envelope.Facts` and the orchestrator persists them via `AppendTurn` (§9.1.1). With `DedicatedPass`, `RunAgentTurn` issues **one** additional structured-output call (facts-only schema) for higher-fidelity extraction at the cost of a model round-trip.

**Checkpoint summary source (Tier-1, §11.5).** The CLI *does* expose the compaction summary — it is the latest file under `CopilotSession.WorkspacePath/checkpoints/`. `SdkNative` (default) reads that file into `CheckpointMirror.SdkSummary`. The envelope's `checkpointSummary` is the **fallback**, used only before the first compaction (no checkpoint exists yet) or when infinite sessions are disabled. `Turn__CheckpointSummarySource` selects `SdkNative` (with envelope fallback) or `EnvelopeOnly`.

**Malformed / missing envelope (fallback).** If the structured output is absent or fails schema validation, treat the whole `response` text as `assistant`, set `terminal=false`, `facts=[]`, `checkpointSummary=<truncated assistant text>`, and emit an `envelope_parse_failed` telemetry warning (alertable). The turn still completes — a parse failure never drops the conversation.


### 11.7 Health & lifecycle
- Liveness: periodic `client.getStatus()`; unhealthy replicas drained.
- Idle: CLI evicts sessions after 30 min — handled by `§11.3` rehydration.
- Graceful shutdown drains in-flight `sendAndWait` before SIGTERM completes.

### 11.8 Agent profiles → native Custom Agents (Tier-1; uses the SDK `customAgents` feature)
Each `AgentProfile` (`§4.7`) maps **1:1 to a native SDK custom agent** (`customAgents` on `CreateSession`): `Key→name`, `Description→description`, `SystemPrompt→prompt`, `AllowedTools→tools`, `Skills→skills`, `McpServers→mcpServers`, `Infer→infer`. We use the SDK's native feature rather than hand-injecting prompts/tools.

- **`base`** — the default agent for `AgentOrchestrator`; pre-selected with the session-config `agent: "base"`. Its `prompt` sets role, safety rules, and the turn-envelope instruction (§11.6); `tools` is the least-privilege MCP set (§12).
- **Specialist personas** exist at **two levels** (complementary):
  - **In-turn** (researcher→editor within one response): native `customAgents` the runtime **auto-delegates** to by intent; `subagent.selected/started/completed/failed` events stream back and feed our trace (§15.6).
  - **Durable / cross-turn / human-in-loop** hand-offs (**v2/deferred**, §8.5): a `SpecialistOrchestrator` DTS sub-orchestration that survives weeks/approvals. **Not in v1** — v1 relies entirely on in-turn native delegation.
- **Orchestrator pattern (optional):** `defaultAgent.excludedTools` hides heavy/dangerous tools from the main agent, forcing delegation to a sub-agent — keeps the main context clean and enforces orchestration/execution separation.

**Where profiles live:** definitions are deployment config (a `profiles/` folder, or `Agent__ProfilesPath`), loaded at worker start into `IReadOnlyDictionary<string, AgentProfile>` and passed as `customAgents`. Adding a persona is a config change, not a code change.

**Tool enforcement** is the `tools` allow-list **plus** the `onPreToolUse` hook (§11.11) as the hard runtime gate (least privilege, §12 / C10).


### 11.9 Server-mode conformance (per `copilot-sdk/docs/setup/backend-services.md`)
Running the CLI headless for many users follows the SDK's documented backend pattern:

| Best practice | How we meet it |
|---|---|
| Persistent headless CLI server (not spawned per request) | internal Container Apps service, ≥2 replicas (§11.1) |
| **Multi-user mode** | client `mode: "empty"`; per-session `gitHubToken` + `availableTools` (§11.2/§11.8) — never an ambient logged-in user |
| Current connection API | `RuntimeConnection.forUri(host:port)` (not the legacy `cliUrl`) |
| Persistent session-state across restarts | Azure Files mount at `/root/.copilot/session-state` (§11.1) |
| HA (single CLI = SPOF) | ≥2 replicas + affinity routing (§11.1/§11.2, C8); see the SDK Scaling & Multi-Tenancy guides |
| Secure SDK↔CLI path (no built-in auth) | VNet-internal only (§16) |
| Per-user OAuth tokens | passed per session from Key Vault (§7, §10.1) |
| Health checks | `client.getStatus()` (§11.7) |
| 30-min idle auto-clean | rehydration from the durable digest (§11.3) |

**Active session cleanup (Tier-2/Tier-3 hook).** Per the doc, a backend should reap sessions to avoid leaks: a periodic worker calls `client.ListSessionsAsync()` and `client.DeleteSessionAsync(id)` for sessions older than a max age **or** whose conversation is terminated/TTL-expired (§5/§8.2). `DeleteSessionAsync` is also the primitive for user-initiated **data deletion** (Tier-3): deleting the CLI session + workspace alongside the entity, the Cosmos conversation + message docs (§14.7), payload blobs, and audit blobs. (`DisposeAsync` only releases memory; `DeleteSessionAsync` removes on-disk session data.)


### 11.10 Scaling &amp; isolation conformance (per `scaling.md` + `multi-tenancy.md`)

**Isolation pattern.** We use **shared CLI + per-session isolation + per-user tokens** — the recommended multi-user pattern: one `mode:"empty"` runtime fleet, isolation by `sessionId` + per-session `gitHubToken` + per-session `AvailableTools`, and ownership checks on resume (§6.2). `mode:"empty"` is a **security requirement** — never the default `copilot-cli` mode on a shared server (it can expose ambient host filesystem/tools). **Escalation:** for tenants with strict data-isolation/compliance needs, move that tenant to **isolated CLI-per-tenant** (scaling.md Pattern 1) — a deployment change, not a code change.

**Horizontal scale.** ≥2 CLI replicas behind the internal service, with **shared Azure Files** session state so any replica resumes any session (the ACI `azureFile` mount pattern from scaling.md). `conversationId` affinity is a warm-cache optimization only (§11.2).

**Vertical scale / concurrency.** Each CLI replica caps active sessions at `Cli__MaxConcurrentSessionsPerReplica` and **LRU-evicts** the oldest by `session.DisposeAsync()` (releases memory; state persists on disk — *not* `DeleteSessionAsync`, which would erase it). KEDA scales replicas on work-item depth.

**Runtime-process settings (because we connect via `forUri`).** `SessionIdleTimeoutSeconds` and `COPILOT_HOME`/`baseDirectory` are **ignored on the client** when attached to an external runtime — set them on the **CLI process** (`Cli__SessionIdleTimeoutSeconds`, `Cli__CopilotHome`). Idle timeout cleans zombie sessions; our durable digest rehydrates anything reclaimed (§11.3).

**Optional — `sessionFs`.** For tenant-aware or object-storage-backed session state (instead of the Azure Files mount), register a `SessionFs` provider on the client + a per-session FS handler. Not required for our design; noted for stricter tenant-storage isolation.


### 11.11 Session hooks (native enforcement, redaction, audit &amp; input guards)
Hooks are callbacks registered on `CreateSession` that fire at defined lifecycle points; returning `null` keeps default behavior. We use them as the **native substrate** for several behaviors the rest of this spec relies on. Hooks run **inline and synchronously inside `RunAgentTurn`** — keep them fast; offload heavy I/O.

| Hook | We use it for | Replaces / closes |
|---|---|---|
| `onPreToolUse` → `allow`/`deny`/`ask` | hard tool allow-list gate (§12); **deny** high-impact mutating tools to route them to the durable approval (§11.11.1); capture `toolArgs` for audit | "enforce at MCP boundary" hand-wave |
| `onPostToolUse` → `modifiedResult` | **redact secrets** from tool results before they reach context/audit; capture `toolResult` for the audit Blob (§15.4) | bespoke "listener redacts"; audit-content source |
| `onUserPromptSubmitted` → modify/filter | **input guardrails / PII redaction / prompt-injection screening** | Tier-3 input-guardrail gap |
| `onSessionStart` → `additionalContext` | inject the rehydration `[Checkpoint]+[Facts]` as context **instead of mutating the user prompt** (§11.3) | cleaner priming |
| `onErrorOccurred`, `onPostToolUseFailure` | error handling, retry guidance, `ReLinkRequired` surfacing, alerting | Tier-2 error-handling gap |
| `onSessionEnd` | record per-session metrics | observability (§15) |

Hooks and the OTel `TelemetryConfig` (§11.4) are complementary: **TelemetryConfig emits spans/traces**; **hooks supply tool args/results (audit content), redaction, and enforcement**. The `onPreToolUse`/`onPostToolUse` pair is the documented audit-trail mechanism (§15.4).

#### 11.11.1 Durable approval vs in-session permission (critical rule)
Hooks and permission handlers run **synchronously inside the activity** and have **no orchestration context** — `WaitForExternalEvent` is orchestrator-only, and blocking the session for a long decision hits the 30-min idle eviction and is not crash-durable. So the **wait never lives in a hook**:
- **Short, in-turn confirmations (seconds–minutes):** capture `permission.requested`, surface it over the stream (§13), and resolve with **`session.respondToPermission(requestId, decision)`** — fully in-session, no DTS.
- **Durable approval (our model, hours–weeks):** capture the **exact** tool call from `permission.requested`, call `respondToPermission(deny)` to end the turn, and return a precise `ApprovalRequest` in `TurnResult`. The **orchestrator** runs the durable gate (§8.4) and `ExecuteApprovedAction` runs the tool **after** approval, feeding the result back into the next turn. (`onPreToolUse → "deny"` is the equivalent capture point when a tool isn't routed through the permission channel.) **Never block a hook/permission for a durable approval.**

### 11.12 Steering &amp; queueing (interrupt / redirect; closes the cancellation gap)
The SDK delivers in-flight messages via `MessageOptions.Mode`: **`"enqueue"`** (default, FIFO next turn) and **`"immediate"`** (steer — injected into the current turn).
- **Queueing is already satisfied** by the orchestrator: each `user-message` event is its own sequential turn, so cross-turn ordering is FIFO by construction (§8.2).
- **Steering / cancellation (Tier-2 gap):** `POST /steer` and `POST /cancel` deliver to the **in-flight `RunAgentTurn` activity** via a **side channel** (Web PubSub group `ctrl:{conversationId}`) — *not* DTS `RaiseEvent`, which reaches the parked orchestrator, not the running session.
  - **Steer:** activity calls **`session.Send({ mode: "immediate" })`** to inject the redirect into the current turn (best-effort; takes effect before the next model call).
  - **Cancel (turn):** activity aborts the turn (the SDK emits the **`abort`** event, `reason: "user initiated"`); `SendAndWaitAsync` returns and the orchestrator records a cancelled turn.
  - **Cancel (conversation):** the orchestrator `Terminate`s the instance.
  - Integration cost: the signal crosses the DTS→activity boundary, so this is the one place we deliberately couple the API to the running activity via the side channel.

### 11.13 Features considered &amp; declined (with reasons)
| SDK feature | Decision | Why |
|---|---|---|
| **Skills** (reusable prompt modules) | **adopt-optional** | compose persona prompts from shared modules (`AgentProfile.Skills`); maintainability win |
| **Plugin Directories** (bundle agents+hooks+MCP+skills) | **adopt-optional** | versioned capability bundles — pairs well with orchestrator versioning (C1) |
| **Image Input** (attachments) | **defer** | add only if a use-case sends screenshots/diagrams (e.g. incident images) |
| **Fleet Mode** (parallel sub-agents) | **decline** | DTS sub-orchestration **fan-out** already gives *durable* parallelism; fleet is non-durable |
| **Cloud Sessions** (GitHub-hosted compute) | **decline (revisit)** | would remove the entire CLI-fleet burden (Azure Files, ≥2 replicas, C8) but runs on GitHub-hosted compute — **data-residency** blocker for an Azure-enterprise; revisit if residency allows |
| **Remote Sessions / Mission Control** | **decline** | we ship our own UI; not surfacing sessions to GitHub web/mobile |
| **MAF integration** | **decline** | DTS is our durable orchestration layer |
| **BYOK / Azure Managed Identity** | **decline** | per-user GitHub Copilot was a deliberate requirement (per-user quota + audit) |


---

## 12. MCP Tool Servers (`Mcp.*`) — mitigates C10

- Each tool domain is an MCP server attached to the CLI (sidecar or separate Container App).
- **Least privilege:** a tool's backing identity must never exceed the user's own rights; scope tokens/permissions narrowly.
- **Mutating tools** must (a) accept and honor an **idempotency key** passed by `ExecuteApprovedAction`/the model, and (b) be gated behind the durable **approval** flow rather than autonomous invocation.
- **Runtime enforcement:** the custom agent's `tools` allow-list (§11.8) **plus** the `onPreToolUse` hook (§11.11) form the hard gate — an out-of-profile tool is denied, and a high-impact mutating tool is **denied in-session** and routed to the durable approval (§11.11.1).
- Tool calls are captured automatically from the Copilot SDK telemetry stream (`§11.4`) as `ToolInvocation` records (name, server, mutating?, idempotencyKey, durationMs, success, large request/response bodies → audit Blob) — MCP servers need no special instrumentation, but **should** set a `mutating` hint and accept an idempotency key. Surfaced in `TurnTelemetry` and emitted to the **observability store only** as audit (`§15.4`) — not stored in the durable entity.
- Reference server `Mcp.Graph`: read-only Graph (mail/calendar/files) tools by default; any write tool flips `Mutating=true` and requires approval.

---

## 13. Streaming Subsystem (`Api/Streaming`) — mitigates C6

### 13.1 Why a separate plane
DTS `customStatus` is durable and replay-safe → used only for **milestones** ("turn started", "awaiting approval", "complete"). Token-by-token output flows over a **non-durable** plane so replay never re-emits tokens.

### 13.2 Web PubSub wiring (exact SDK events)
- Create the session with **`streaming: true`**. In `RunAgentTurn` (§10.1) subscribe to the ephemeral streaming events and forward them to `IWebPubSubPublisher.PublishToGroup("conv:{conversationId}", …)`:
  - **`assistant.message_delta`** (`deltaContent`) → token stream (the main payload).
  - `assistant.intent` (status line), `assistant.reasoning_delta` (if surfacing reasoning), `tool.execution_start` / `tool.execution_progress` / `tool.execution_partial_result` / `tool.execution_complete` (tool activity), `subagent.selected/started/completed` (§11.8).
  - **`session.idle`** = turn complete (this is the signal `SendAndWaitAsync` already awaits).
- Client calls `GET /conversations/{id}/negotiate` first for a Web PubSub access URL scoped to group `conv:{conversationId}`.
- Final, durable answer is in `TurnResult.AssistantText` (source of truth). On reconnect, fetch `GET /conversations/{id}` and reconcile against any partial stream.

### 13.3 Delivery guarantees
Stream = best-effort. Durable record = exactly the final content. Client MUST reconcile on reconnect; never treat the stream as authoritative.

---

## 14. Shared Infrastructure & Storage (`Shared`)

### 14.1 Key Vault & secrets (mitigates C5, C10)
- Secrets per user: `gh-token-{oid}`, `gh-refresh-{oid}`, `gh-exp-{oid}`. HMAC signing key for state/approval tokens. All names come from `SecretNames` (`§3.7`) — never string literals.
- **Non-user integration secrets:** `webhook-sign-{source}` (`§6.5`), external-service API keys, `smtp-password` — read via `ISecretProvider` (`§14.5`), not the token broker.
- **Direct access + in-memory cache.** Secrets are read **directly from Key Vault** via the SDK (`SecretClient` + shared `AzureCredential`, `§3.6`) and cached **in memory** with a standard eviction TTL (`Secrets:CacheTtlSeconds`, default 300s). **No Key Vault references in App Configuration** — App Configuration holds only non-secret settings (`§14.8`).
- RBAC: `Key Vault Secrets User` for the app UAMI(s) (`§3.6`). Soft-delete + purge protection ON. Private Endpoint.
- Never log secret values; per-user tokens via `ITokenBroker` (`§7.3`), all other secrets via `ISecretProvider` (`§14.5`).

### 14.2 Azure Files
- File share mounted into the Copilot CLI replicas at `/root/.copilot/session-state`. Premium tier for IOPS. Survives replica restarts.

### 14.3 IPayloadStore + Blob (mitigates C4)
```csharp
public interface IPayloadStore {
    Task<PayloadRef> PackAsync(string content, string contentType);   // inline ≤200KB else Blob
    Task<string> UnpackAsync(PayloadRef pref);
}
```
- Blob container `payloads/`, Private Endpoint, MI access. Blob name = `sha256` (dedupe). Lifecycle: tie blob expiry to DTS autopurge / conversation TTL to avoid orphans.

### 14.4 Outbound HTTP & resilience (`IHttpClientFactory` + typed clients)
All outbound HTTP to non-Azure-SDK endpoints — approver notifications (`§10.2`), webhook callbacks, the GitHub OAuth token exchange (`§7.2`), `IToolInvoker`/`ExecuteApprovedAction` backend calls (`§10.3/§10.7`), and the `Mcp.*` servers' upstream calls (`§12`) — goes through **typed `HttpClient`s created by `IHttpClientFactory`**. **Never `new HttpClient()`.**

- **Standard resilience handler.** Each typed/named client registers `AddStandardResilienceHandler()` (`Microsoft.Extensions.Http.Resilience`): total-request timeout, per-attempt timeout, bounded exponential retry with jitter (**idempotent verbs only**), and a circuit breaker. Defaults bind from `Http__StandardResilience__*` (`§18`).
- **Trace propagation.** A `DelegatingHandler` injects the W3C `traceparent`/`tracestate` from `Activity.Current` plus the mandatory correlation ids (`§15.1`) as headers, so external calls join the unified trace (`§15.5`).
- **Idempotency.** For mutating calls the handler forwards the replay-stable `idempotencyKey` (`§3.1`) as an `Idempotency-Key` header so downstream services can dedupe (`§10.3`, `C2`).
- **Auth.** Azure targets use the shared `AzureCredential` (`§3.6`) bearer via a token handler; external targets attach a per-client secret from `ISecretProvider` (`§14.5`) — never an inline literal.
- **Egress control.** Each client is pinned to an allow-listed host set (`Http__EgressAllowList`, `§16`); calls to non-listed hosts fail fast.
- **Layering with DTS retries.** Transport resilience covers a *single* call inside an activity; the activity-level retry table (`§3.5`) is the durable backstop. Keep transport retries short so DTS owns long/durable retry.

### 14.5 Secrets access (`ISecretProvider` — generalizes §14.1)
`ITokenBroker` (`§7.3`) owns per-`oid` GitHub tokens; **all other** secrets (webhook signing keys, external API keys, SMTP credentials, the HMAC state/approval key) are read through a general provider:
```csharp
public interface ISecretProvider {
    Task<string> GetAsync(string name, CancellationToken ct);          // direct Key Vault read, in-memory cache
    Task<string> GetRequiredAsync(string name, CancellationToken ct);  // throws if absent
}
```
- **Direct Key Vault + in-memory cache.** Backed by `SecretClient` + the shared `AzureCredential` (`§3.6`); reads secrets **directly** from Key Vault (**no Key Vault references** in App Configuration, `§14.8`) and caches each value **in memory** with a standard eviction TTL (`Secrets:CacheTtlSeconds`, default 300s) + jittered background refresh; **never logs values** (`§16`).
- **Names from constants.** All secret names come from `SecretNames` (`§3.7`) — never string literals.
- `ITokenBroker` layers **on top of** `ISecretProvider` (per-`oid` token semantics stay in the broker).

### 14.6 Business-artifact blob I/O (`IBlobStore` — distinct from `IPayloadStore`)
`IPayloadStore` (`§14.3`) is a **DTS-boundary envelope** (sha256/dedupe-addressed, tied to conversation TTL). Business artifacts — an input document a turn must read, a user-facing deliverable a turn produces — use a separate, **path-addressed** store:
```csharp
public interface IBlobStore {
    Task<string> PutAsync(string container, string path, Stream content, string contentType, CancellationToken ct); // -> blob uri
    Task<Stream> GetAsync(string container, string path, CancellationToken ct);
    Task<Uri>    GetReadSasAsync(string container, string path, TimeSpan ttl, CancellationToken ct);                 // scoped user download
    Task         DeleteAsync(string container, string path, CancellationToken ct);
}
```
- Human-meaningful paths (e.g. `artifacts/{conversationId}/{turnId}/{name}`), caller-set content type, MI access via the shared `AzureCredential` (`§3.6`), Private Endpoint (`§16`).
- Independent lifecycle from payloads/audit (its own container `Blob__ArtifactsContainer`, `§18`). Large artifacts still cross DTS boundaries as a `PayloadRef` **pointer** (`§4.1`) — the bytes live here, the pointer travels.
- Deletion participates in the GDPR data-deletion flow (Appendix C / plan Phase 13c).

### 14.7 Conversation store (Cosmos DB — display/history/list system-of-record)
The `ConversationStateEntity` (`§9.1`) is the **rehydration** memory (trimmed + summarized); it is deliberately *not* a full transcript. A separate **Cosmos DB (NoSQL API)** store is the **system-of-record for display** — the complete message log, the per-user conversation list, and the metadata behind the management API (`§5.1`). This is a **CQRS split**: the entity is the write/rehydration model; Cosmos is the read/history model. Cosmos **never** holds orchestration/rehydration state (that stays in DTS) and **never** holds tool bodies (audit-only, `§15.4`).

```csharp
public interface IConversationStore {   // `conversations` container, PK = /ownerOid
    Task UpsertAsync(ConversationSummary c, CancellationToken ct);
    Task<ConversationSummary?> GetAsync(string ownerOid, string conversationId, CancellationToken ct);   // ownership check
    Task<Page<ConversationSummary>> ListAsync(string ownerOid, string? cursor, int limit, CancellationToken ct);
    Task DeleteAsync(string ownerOid, string conversationId, CancellationToken ct);
}
public interface ITranscriptStore {      // `messages` container, PK = /conversationId
    Task AppendAsync(MessageRecord m, CancellationToken ct);                              // Id = "{turnId}-{role}" → idempotent upsert (C2)
    Task<Page<MessageRecord>> ReadAsync(string conversationId, string? cursor, int limit, CancellationToken ct);
    Task DeleteConversationAsync(string conversationId, CancellationToken ct);
}
```

- **`conversations`** — PK `/ownerOid`; one `ConversationSummary` (`§4.9`) per conversation. "List my conversations" is a single-partition query. **Subsumes the former `IConversationDirectory`** (ownership lookups, `§6.2`).
- **`messages`** — PK `/conversationId`; one `MessageRecord` per message, ordered by `Index`; whole-transcript reads/pagination are single-partition. (Hierarchical PK `[ownerOid, conversationId]` is an acceptable alternative.)
- **Write path (durable, idempotent).** Only the `PersistTranscript` activity (`§10.8`) writes here — called by the orchestrator after `AppendTurn` (`§8.2`), never the orchestrator (no I/O) or the entity (kept small). Consistency: **session**; `TurnResult` in the durable plane stays source of truth for the model — Cosmos is the display record.
- **Large bodies.** Cosmos caps items at 2 MB; text over `Payload__InlineMaxBytes` is stored as a `PayloadRef` to Blob (`§14.3`), inline only when small.
- **Retention & deletion.** `messages` carry a TTL (`Cosmos__TranscriptTtlDays`); `DELETE /conversations/{id}` (`§5.1`) removes the conversation + message docs; GDPR hard-purge (`§11.9`) additionally purges audit blobs + App Insights.
- **Security.** Private Endpoint + Managed Identity data-plane RBAC (`Cosmos DB Built-in Data Contributor`) via the shared `AzureCredential` (`§3.6`), encryption at rest (CMK optional); no secrets (redacted upstream, `§11.11`). The **change feed** (optional) can push messages to AI Search for semantic history search.

### 14.8 Configuration store (Azure App Configuration)
All **non-secret** settings in `§18` are held in **Azure App Configuration**, not scattered as raw Container Apps env vars. Both the API and Worker hosts add the provider at startup (`builder.Configuration.AddAzureAppConfiguration(...)`, MI via the shared `AzureCredential` — UAMI in prod, `DefaultAzureCredential` locally, `§3.6`) so everything still binds through `IOptions<T>` (keys from `ConfigKeys`, `§3.7`).

- **Per-environment labels.** Each key exists once per env via App Configuration **labels** (`dev`/`test`/`prod`); the host selects its label from `ASPNETCORE_ENVIRONMENT` — no per-env key duplication.
- **No secrets in App Configuration.** App Configuration stores **non-secret settings only** — no secret values and **no Key Vault references**. Secrets are read **directly from Key Vault** by `ISecretProvider` (`§14.5`) on demand and cached **in memory** with a standard eviction TTL (`Secrets:CacheTtlSeconds`, `§14.1`).
- **Feature flags (optional).** Roll-outs (e.g. `DedicatedPass` fact extraction, proactive compaction) can be App Configuration **feature flags** toggled without redeploy.
- **Dynamic refresh.** A **sentinel key** (`AppConfig:Sentinel`) + `IOptionsMonitor<T>` lets non-secret operational knobs (retry caps, budgets, thresholds) change without a restart; determinism-sensitive orchestrator behavior stays deploy-time (`§8.1`).
- **Bootstrap.** Only `AppConfig__Endpoint` (+ `ASPNETCORE_ENVIRONMENT`) is a real env var; App Configuration serves the rest of `§18`.
- **Security.** Private Endpoint + Managed Identity **`App Configuration Data Reader`** (`§18`); no public access. (Secrets never touch App Configuration — they stay in Key Vault, `§14.1`.)

---

## 15. Observability (`Shared` + DTS dashboard) — mitigates C9

### 15.1 Correlation (mandatory)
- `CorrelationMiddleware` (API) + worker `ITelemetryInitializer` stamp every span/log/metric with `conversationId`, `instanceId`, `oid`, `turnId`, and (in activities) `sessionId`.
- Propagate through DTS via input fields and `Activity` tags. No telemetry without these.

### 15.2 Three complementary lenses (inner-loop tool traces are first-class — F1)
- **Copilot SDK `TelemetryConfig` (inner loop):** OpenTelemetry spans for the model call **and every tool invocation** (name, args, result, duration, success), plus `assistant.usage` events (`apiEndpoint`, token counts). Exported via OTLP to the same App Insights resource; large tool bodies go to the **audit Blob**. This is the authoritative, **audit-only** record of what happened *inside* `sendAndWait` — DTS never sees it, and it is never re-injected into context. Captured by `CopilotTelemetryListener` (`§11.4`).
- **App Insights (rollup + correlation):** `TurnTelemetry` custom events join the SDK spans to the durable plan via `conversationId`+`instanceId`+`turnId`+`sessionId`+`oid` (`§15.1`). Includes the full `ToolInvocation` trace and any `CompactionEvent`.
- **DTS dashboard (outer plan):** instance list, full replay history, input/output, pending external events (open approvals), sub-orchestration drill-down, pause/resume/terminate/restart/rewind. RBAC: `Durable Task Data Reader` (SRE view) / `Durable Task Data Contributor` (control plane).

End-to-end trace: a single OTel trace id flows API -> orchestrator -> activity:RunAgentTurn -> Copilot SDK -> tool, so one query reconstructs a turn from HTTP request down to each tool call. **The Copilot tool spans nest under the DurableTask activity span in the same trace** (`§15.5`). Note: the **DTS dashboard is not an OTel span viewer** — span trees render in App Insights/Jaeger; the dashboard surfaces a `traceId` + tool summary that deep-links to them (`§15.5`).

### 15.3 Alerts (Azure Monitor)
- Failed orchestrations; activity retry exhaustion.
- Pending approvals older than SLA.
- CLI replica unhealthy (`getStatus` failures).
- Token refresh failure rate; `ReLinkRequired` count.
- **Context-rot signals (F2):** rising `CompactionEvent` frequency, `AfterTokens` trending up, tool-result eviction rate.
- DTS autopurge configured per task hub.

### 15.4 Tool-response audit (F1 — observability store only)
- Every inner-loop tool response is captured as a `ToolInvocation` and sent to the **observability store only**: App Insights (span/event) for metadata + small bodies, and an **audit Blob** (`audit/`, sha256-addressed, Private Endpoint, MI-only) for large request/response bodies, referenced by `AuditBlobUri`.
- **Purpose: audit / compliance only.** Tool responses are **not** written to `ConversationStateEntity`, are **not** part of the rehydration digest, and are **never** re-injected into the model context. If the model needs a prior tool result, it re-invokes the tool.
- **Retention:** the audit Blob has its own lifecycle/retention tier, independent of conversation TTL, so compliance retention can outlive the conversation.
- **Security:** redact secrets in the listener before emitting; bodies live only in the private audit Blob with MI-only access, never in logs.

### 15.5 Unified distributed trace + DTS dashboard visibility (makes Copilot spans reachable from the dashboard)

**Reality check.** The Durable Task Scheduler **dashboard** is an orchestration-instance viewer (status, history, input/output, custom status, pending events, pause/resume/terminate). It is **not** an OpenTelemetry span explorer — OTel span *trees* (including Copilot's) render in an OTLP backend (App Insights / Jaeger / Grafana). So "Copilot spans in the DTS dashboard" is realized as: **one unified trace** in App Insights + a **dashboard pivot** (traceId + tool summary in custom status) that deep-links to it.

**1. One TracerProvider, one trace.** Register both ActivitySources on the same provider and export to the same App Insights:
- `AddSource("Microsoft.DurableTask")` — DTS auto-emits a parent span per orchestration and child spans per activity / sub-orchestration / timer, and propagates **W3C trace context** automatically.
- `AddSource("<Copilot SDK ActivitySource>")` — the SDK `TelemetryConfig` (`§11.4`) emits the model span and per-tool spans.
- Same OTLP/Azure Monitor exporter for API, Worker, and the SDK. With the **Durable Task SDK** (our stack), distributed tracing is on simply by registering `.AddSource("Microsoft.DurableTask")` — the `DistributedTracingEnabled:V2` `host.json` flag is **Durable Functions-only** and does not apply here.

**2. Make Copilot spans children of the activity span.** `RunAgentTurn` executes inside the `activity:RunAgentTurn` span the DTS SDK creates. Flow `Activity.Current`'s `traceparent` into the Copilot SDK (it accepts ambient OTel context / trace-context propagation) so the model + tool spans attach as **children** of the activity span. Resulting single trace:
```
create_orchestration (client, from API)
└─ orchestration: AgentOrchestrator_v1 (server)
   ├─ activity: RunAgentTurn
   │  └─ copilot.sendAndWait
   │     ├─ tool: graph.listIncidents
   │     └─ tool: graph.draftMessage
   ├─ activity: ExecuteApprovedAction
   └─ (timer) approval wait
```
Because trace context propagates, this is **one** trace in App Insights — query by `instanceId` (Transaction search) and the Copilot tool spans appear nested under the orchestration. The architecture invariant holds: trace context is correlation metadata, **not** a tool call routed through DTS.

**3. Surface it in the DTS dashboard (the pivot).** Per turn, `RunAgentTurn` returns `TraceId` + a compact `ToolSummary` (tool names, counts, durations, success — **metadata only, no bodies**); the orchestrator writes them via `SetCustomStatus`. The DTS dashboard renders custom status, so an operator sees, on the instance: the active `traceId` and "this turn called N tools (…)" — and clicks the `traceId` deep-link to open the full span tree in App Insights. Optionally include the App Insights/Grafana trace URL in custom status for a one-click jump.

**4. Replay safety.** Never create spans **in the orchestrator** — replay would duplicate them. All Copilot/tool spans originate **inside the activity** (`RunAgentTurn`), which the DTS SDK already scopes to a non-replayed activity span. Custom status is set by the orchestrator but carries only ids/metadata.

**Net effect:** the dashboard shows *that* a turn ran tools and *where to see them*; App Insights shows the *full Copilot span tree* in the same trace as the durable orchestration. That is the faithful way to make the Copilot OTel spans visible/reachable from the Durable Task Scheduler dashboard. For a single pane that co-locates this trace with metrics and logs, see **§15.6 (Grafana)**.


### 15.6 Grafana single pane (Azure-native: App Insights + Azure Managed Grafana)

Grafana is the **primary observability pane**: it co-locates the unified distributed trace (§15.5), metrics, and logs so the Copilot tool spans and the durable orchestration are viewed together. **Chosen stack: Azure-native** — telemetry lands in **Application Insights** (Log Analytics workspace) and **Azure Managed Grafana** queries it through the **Azure Monitor** data source. No self-managed trace/metric/log backends.

**Honest scope.** Grafana is **read-only observability**. Durable Task **control-plane** actions — pause / resume / terminate / restart / rewind — remain in the **DTS dashboard** (or the management API). The Grafana panes therefore **deep-link** to the DTS dashboard per instance for any action.

**Telemetry pipeline (Azure-native — usually no Collector):**
```
API + Worker + Copilot SDK (Microsoft.DurableTask + Copilot ActivitySources)
      │  Azure Monitor OpenTelemetry Distro (UseAzureMonitor) — direct export
      ▼
Application Insights  (workspace-based → Log Analytics)
      ├─ requests       ← orchestration / activity spans
      ├─ dependencies   ← copilot model + tool spans (tag copilot.tool.name)
      ├─ customMetrics  ← assistant.usage tokens, compaction sizes
      ├─ customEvents   ← CompactionEvent (beforeTokens/afterTokens)
      └─ traces         ← worker / API logs
      ▼
Azure Managed Grafana ── Azure Monitor data source (MSI) → KQL + Azure Traces over the workspace
```
A central **OpenTelemetry Collector is optional** — add one only to enforce redaction/routing in one place; it forwards to App Insights via the `azuremonitor` exporter. The default is direct export from each service (`UseAzureMonitor`).

**Dashboards (build these panels — all on the one Azure Monitor data source):**
- **Trace panel (Azure Traces):** query by `operation_Id` (= `traceId`); App Insights returns the end-to-end transaction — the single span tree from §15.5 with Copilot tool spans (in `dependencies`) nested under `activity:RunAgentTurn` (in `requests`).
- **Turn metrics (KQL over `customMetrics`/`dependencies`):** prompt/completion tokens, tool call rate / latency p95 / error %, `CompactionEvent` frequency and before/after tokens (context-rot, F2), approval-pending age, orchestration failure rate.
- **Logs (KQL over `traces`):** filtered by `customDimensions.conversationId`; secrets pre-redacted (§11.4).
- **Conversation drilldown:** a variable-driven dashboard keyed by `conversationId` / `traceId` → trace, tokens, tools, compaction, logs, and a **data link** to open that instance in the DTS dashboard. (See `observability/grafana-dashboard-conversation.json`.)

**Correlation glue (the §15.1 ids do the work):**
- **One transaction.** W3C correlation makes `operation_Id == traceId` and `operation_ParentId == parent spanId`, so the whole turn is one App Insights end-to-end transaction and one Grafana trace.
- **Trace ↔ logs ↔ metrics** join on `traceId` + the mandatory tags `conversationId`+`instanceId`+`turnId`+`sessionId`+`oid` (carried in `customDimensions`).
- **DTS dashboard pivot:** the `traceId` + tool summary the orchestrator writes to `customStatus` (§15.5) deep-links both ways — Grafana → DTS dashboard (for control) and DTS dashboard → Grafana/App Insights (for the span tree).

**OSS alternative (vendor-neutral).** If portability is ever required, swap App Insights for an OTLP Collector → **Tempo** (traces) + **Loki** (logs) + **Prometheus/Mimir** (metrics), with Grafana querying those three. Same dashboards conceptually; different data sources.


---

## 16. Networking & Security

- VNet-integrated Container Apps environment; internal LB for Workers↔CLI and CLI↔MCP.
- Private Endpoints: DTS, Key Vault, Blob, Cosmos DB, App Configuration, Web PubSub, App Insights ingestion.
- Public ingress only at Front Door/WAF → APIM → Agent API.
- Managed Identity everywhere for service-to-service; **no secrets on the Worker→DTS path**.
- Per-user GitHub token lives only in activity-local memory; never in inputs, status, entity state, or logs.
- **Outbound egress is controlled.** External calls (Teams/Graph notify, webhook callbacks, GitHub OAuth/token endpoints) leave only through the typed-client **egress allow-list** (`Http__EgressAllowList`, `§14.4`) via the environment's controlled egress (NAT gateway / Azure Firewall); no unrestricted worker egress.
- **Inbound webhooks** (`§6.5`) are HMAC-verified with a replay window and are **not** Entra-authenticated; they carry no ambient user identity and can only `RaiseEvent` on an existing conversation.
- Prompt-injection posture: least-privilege MCP + approval gate on mutations limit blast radius (residual risk acknowledged).

---

## 17. Challenge → Mitigation Traceability

| ID | Challenge | Design decision | Implemented in |
|---|---|---|---|
| C1 | Orchestrator versioning mid-wait | D1 side-by-side versioned orchestrators + SLA/TTL drain | `§8.1`, `§8.3` |
| C2 | Duplicate side-effects on retry | D2 idempotency entity + replay-stable keys + downstream key | `§9.3`, `§10.1`, `§10.3`, `§8.4` |
| C3 | Lossy context after CLI eviction | D3 structured digest + re-attach tools | `§4.4`, `§9.1`, `§11.3` |
| C4 | 1 MB payload ceiling | D4 PayloadRef + Blob offload + entity size guard | `§4.1`, `§9.1`, `§14.3` |
| C5 | Token expiry / refresh races / leak | D5 token lease + broker + oid-only inputs | `§7.3`, `§9.2`, `§10.1`, `§14.1` |
| C6 | Streaming vs replay | D6 two delivery planes | `§10.1` step6, `§13` |
| C7 | Idle-instance scale | D7 TTL timer + autopurge + resume-from-digest | `§8.2`, `§5`, `§15.3` |
| C8 | CLI SPOF / affinity | D8 ≥2 replicas + affinity + Azure Files | `§11.1`, `§11.2`, `§14.2` |
| C9 | Cross-layer observability | D9 mandatory correlation + two lenses | `§15` |
| C10 | Token/tool blast radius | D10 least-privilege MCP + approval gate | `§12`, `§8.4`, `§16` |
| F1 | Total telemetry + tool-response **audit** | D11 SDK `TelemetryConfig`/OTel -> observability store only (audit Blob for large bodies); not in entity, not re-injected | `§4.5`, `§11.4`, `§15.2`, `§15.4` |
| F2 | Context rot | D12 SDK-managed compaction (auto ~80%); durable digest mirrors the latest CLI checkpoint | `§4.6`, `§11.5`, `§9.1` |

---

## 18. Configuration Reference

Bind via `IOptions<T>` using the `ConfigKeys` constants (`§3.7`); values from **Azure App Configuration** (`§14.8` — non-secret settings, per-environment labels), with Container Apps env vars as bootstrap/overrides. Secrets are **not** here — they are read directly from Key Vault and cached in memory (`§14.1`/`§14.5`).

| Setting | Used by | Example / notes |
|---|---|---|
| `Azure__ManagedIdentityClientId` | API, Worker | User-Assigned MI clientId used in **prod** (`ManagedIdentityCredential`); ignored locally where `DefaultAzureCredential` is used (`§3.6`) |
| `AppConfig__Endpoint` | API, Worker | Azure App Configuration endpoint (MI auth); the provider loads every key below by env **label** (`§14.8`) |
| `Dts__Endpoint` | API, Worker | `myscheduler-xyz.westus2.durabletask.io` |
| `Dts__TaskHub` | API, Worker | `prod-agent-hub` |
| `Cli__BaseHost` | Worker | internal DNS of CLI service (affinity-aware) |
| `Cli__Port` | Worker | `4321` |
| `Cli__Model` | Worker | `gpt-4.1` |
| `Cli__SessionIdleTimeoutSeconds` | CLI runtime | idle-session cleanup; set on the **runtime process** (with `forUri`, client value is ignored) — e.g. `1800` |
| `Cli__CopilotHome` | CLI runtime | `COPILOT_HOME` for the runtime process — per-replica/tenant isolation (multi-tenancy.md) |
| `Cli__MaxConcurrentSessionsPerReplica` | Worker | active-session cap per CLI replica; LRU-evict (disconnect, not delete) beyond it (scaling.md) |
| `KeyVault__Uri` | API, Linking, Worker | `https://kv-agent.vault.azure.net/` |
| `Blob__Endpoint` | Worker, API | payload store account |
| `Blob__Container` | Worker | `payloads` |
| `Blob__ArtifactsContainer` | Worker, API | `artifacts` — business-artifact store (`§14.6`), separate from `payloads`/`audit` |
| `Http__StandardResilience__TotalRequestTimeoutSeconds` | Worker, API | `30` — outbound HTTP total timeout (`§14.4`) |
| `Http__StandardResilience__AttemptTimeoutSeconds` | Worker, API | `10` — per-attempt timeout (`§14.4`) |
| `Http__StandardResilience__RetryMaxAttempts` | Worker, API | `3` — idempotent verbs only (`§14.4`) |
| `Http__StandardResilience__CircuitBreakerFailureRatio` | Worker, API | `0.1` — breaker trip ratio (`§14.4`) |
| `Http__EgressAllowList` | Worker, API | comma-separated outbound host allow-list (`§14.4`, `§16`) |
| `Secrets__CacheTtlSeconds` | Worker, API | `300` — `ISecretProvider` cache TTL (`§14.5`) |
| `Webhook__Sources` | API | enabled webhook source keys (`§6.5`) |
| `Webhook__SignatureToleranceSeconds` | API | `300` — timestamp/nonce replay window (`§6.5`) |
| `Cosmos__Endpoint` | API, Worker | Cosmos DB account URI (MI auth, `§14.7`) |
| `Cosmos__Database` | API, Worker | `agent` |
| `Cosmos__ConversationsContainer` | API, Worker | `conversations` (PK `/ownerOid`, `§14.7`) |
| `Cosmos__MessagesContainer` | API, Worker | `messages` (PK `/conversationId`, `§14.7`) |
| `Cosmos__TranscriptTtlDays` | Worker | message retention TTL (e.g. `365`; `-1` = no expiry) |
| `WebPubSub__Endpoint` | API | streaming hub |
| `WebPubSub__Hub` | API | `agentstream` |
| `GitHub__ClientId` | Linking | OAuth app |
| `GitHub__ClientSecret` | Linking | Key Vault reference |
| `GitHub__RedirectUri` | Linking | `/api/link/github/callback` |
| `GitHub__Scopes` | Linking | least-privilege scope list |
| `Entra__Authority` | API | tenant authority |
| `Entra__Audience` | API | API app registration id |
| `Orchestrator__CurrentVersion` | API, Worker | `v1` |
| `Conversation__TtlDays` | Worker | `14` |
| `Payload__InlineMaxBytes` | Worker, API | `204800` (200 KB) |
| `Entity__MaxStateBytes` | Worker | `819200` (800 KB) |
| `Approval__DefaultSla` | Worker | `3.00:00:00` (3 days) |
| `Telemetry__OtlpEndpoint` | Worker, API | OTLP/App Insights exporter endpoint |
| `Telemetry__AuditBlobContainer` | Worker | `audit` — tool-response audit bodies (observability store) |
| `Telemetry__CaptureToolBodies` | Worker | `true` — write full tool request/response to the audit Blob |
| `Telemetry__RedactSecrets` | Worker | `true` — redact secrets before emitting tool telemetry |
| `Compaction__InfiniteSessionsEnabled` | Worker | `true` — persist the CLI session workspace (checkpoints) so it survives and resumes (§11.5) |
| `Compaction__ProactiveCompactBeforePark` | Worker | `true` — call `session.Rpc.Compaction.Compact()` before parking on a long approval/hand-off (§11.5) |
| `Compaction__BackgroundCompactionThreshold` | Worker | `0.80` — `infiniteSessions.backgroundCompactionThreshold` at CreateSession (rarely changed) |
| `Telemetry__RegisterDurableTaskSource` | Worker, API | `true` — add `Microsoft.DurableTask` ActivitySource to the TracerProvider |
| `Telemetry__RegisterCopilotSource` | Worker | `true` — add the Copilot SDK ActivitySource so its spans export to the same trace |
| `Telemetry__DistributedTracingEnabled` | Worker, API | `true` — emit + propagate W3C trace context (Durable **Task SDK**: via `.AddSource("Microsoft.DurableTask")`; the `host.json` V2 flag is Functions-only) |
| `Telemetry__PublishTraceIdToCustomStatus` | Worker | `true` — write `traceId` + tool summary to orchestration customStatus (dashboard pivot) |
| `AppInsights__ConnectionString` | Worker, API | App Insights connection string (Azure Monitor OTel Distro target) |
| `AppInsights__ResourceId` | infra | App Insights component resource id used by Grafana panels (`${appInsightsResourceId}`) |
| `Grafana__Stack` | infra | `azure-managed` (chosen — Azure Managed Grafana + Azure Monitor over App Insights). `oss` (Tempo/Loki/Prometheus) is the alternative |
| `Grafana__DtsDashboardBaseUrl` | infra | base URL used by Grafana data links to deep-link an instance into the DTS dashboard |

| `Agent__ProfilesPath` | Worker | folder/section of `AgentProfile` definitions (base + personas, §11.8) |
| `Agent__DefaultPersona` | Worker | `base` |
| `Turn__FactExtractionMode` | Worker | `Inline` (default) or `DedicatedPass` (§11.6) |
| `Turn__CheckpointSummarySource` | Worker | `SdkNative` (read latest workspace checkpoint; envelope fallback) or `EnvelopeOnly` (§11.6) |
| `Turn__EnvelopeSchemaStrict` | Worker | `true` — validate structured output; on failure use the malformed-envelope fallback (§11.6) |

**Managed Identity role assignments** (all assigned to the **User-Assigned Managed Identity** attached to each app, `§3.6`): API → `Durable Task Data Contributor`, `Key Vault Secrets User`, Web PubSub `Service Owner`, Blob `Storage Blob Data Contributor`, `Cosmos DB Built-in Data Contributor`, `App Configuration Data Reader`. Worker → `Durable Task Data Contributor`, `Key Vault Secrets User`, Blob `Storage Blob Data Contributor`, `Cosmos DB Built-in Data Contributor`, `App Configuration Data Reader`. Operators → `Durable Task Data Reader`/`Contributor` for the dashboard.

---

## 19. Deployment (`infra/` — Bicep modules)

| Module | Provisions |
|---|---|
| `network.bicep` | VNet, subnets, Private DNS zones, Private Endpoints (DTS, KV, Blob, Cosmos DB, App Configuration, WebPubSub, AppInsights) |
| `identity.bicep` | User-Assigned Managed Identities (`agent-api`, `agent-worker`) + all §18 role assignments targeting them (§3.6) |
| `dts.bicep` | `Microsoft.DurableTask/schedulers` (Dedicated SKU) + task hubs (dev/test/prod) + autopurge policy |
| `keyvault.bicep` | Key Vault (RBAC, soft-delete, purge protection) + access role assignments |
| `appconfig.bicep` | Azure App Configuration store + per-env labels + Key Vault references + MI `App Configuration Data Reader` (§14.8) |
| `storage.bicep` | Storage account: Blob containers `payloads`/`audit`/`artifacts` + Azure Files share for CLI sessions |
| `cosmos.bicep` | Cosmos DB (NoSQL) account + `agent` DB + `conversations` (PK `/ownerOid`) / `messages` (PK `/conversationId`) containers (autoscale, TTL) + MI data-plane RBAC (`§14.7`) |
| `webpubsub.bicep` | Web PubSub (or SignalR) hub `agentstream` |
| `containerapps.bicep` | Environment + apps: `agent-api` (external), `agent-worker`, `copilot-cli` (internal, ≥2 replicas, Files mount), `mcp-graph` (internal); KEDA scalers; each app attaches its User-Assigned MI (§3.6) |
| `monitor.bicep` | Log Analytics, App Insights, alert rules (`§15.3`) |
| `observability.bicep` | Log Analytics workspace + workspace-based Application Insights (the telemetry sink for traces/metrics/logs) |
| `grafana.bicep` | Azure Managed Grafana + Azure Monitor data source (MSI) over the App Insights workspace + provisioned dashboards (§15.6) |
| `main.bicep` | Composition + outputs (endpoints, MI principal ids) |

**Scale rules:** `agent-api` HTTP concurrency; `agent-worker` KEDA on DTS work-item depth; `copilot-cli` CPU/concurrent sessions, min replicas = 2.

**Build note:** `copilot-cli` image built from GitHub releases (pin `COPILOT_VERSION`); push to your registry. No official image exists.

---

## 20. Sequence Flows

### 20.1 Single turn (no approval)
```
Client →POST /chat→ API → RaiseEvent("user-message")
 → DTS push → Worker → AgentOrchestrator: NextTurnIndex, GetDigest
 → CallActivity RunAgentTurn:
      Idempotency.TryBegin → TokenBroker.Get(oid) → Unpack prompt/digest
      → CopilotClient.For(convId) [mode:empty] → Resume / Create(customAgents,hooks,streaming:true)
      → onSessionStart primes [Checkpoint]+[Facts] → stream assistant.message_delta to WebPubSub
      → SendAndWait (waits session.idle) → ParseTurnEnvelope (directives+facts+summary)
      → Pack result → EmitTelemetry → Idempotency.Complete
 → Orchestrator SetCustomStatus + AppendTurn (+ RecordCheckpoint if compacted) → park
```

### 20.2 Approval gate
```
RunAgentTurn → {needsApproval, approvalId}
 → NotifyApprover (Teams card / email w/ signed token)
 → Orchestrator parks on WaitForExternalEvent("approval-{id}") + SLA timer
 → Approver →POST /approvals/{id}→ API verifies token → RaiseEvent("approval-{id}")
 → if approved: ExecuteApprovedAction (idempotent) → loop continues
```

### 20.3 Multi-agent hand-off
```
(v2) RunAgentTurn → {handoffTo:"billing"} → CallSubOrchestrator(SpecialistOrchestrator_v2)
 → Specialist runs own RunAgentTurn loop (own sessionId, own MCP subset)
 → returns TurnResult → parent AppendHandoff → parent continues (single user-facing convo)
```

### 20.4 Rehydration after 30-min eviction
```
Turn1: Create session, answer, AppendTurn (facts extracted) → park
 ...40 min idle: CLI evicts session; DTS instance stays alive (zero cost)...
Turn2: RaiseEvent → GetDigest → RunAgentTurn:
        Resume(sessionId) throws → Create(sessionId) → prime from structured digest
        → SendAndWait with full context restored → AppendTurn → park
```

### 20.5 Token refresh mid-turn
```
RunAgentTurn SendAndWait → GitHub 401
 → TokenBroker.Refresh under TokenLeaseEntity[oid] (serialized) → new token
 → retry SendAndWait once in-attempt → success
 (hard invalid_grant → ReLinkRequired terminal turn surfaced to user)
```

---

## 21. Acceptance Criteria (generate tests from these)

### 21.1 API (`Api.Tests`)
- Rejects requests with wrong `aud`/tenant/expired token (401).
- `/chat` to a conversation the caller doesn't own → 403.
- `/chat` to a terminal+dormant conversation → resumes transparently (new instance, same handle).
- `/approvals/{id}` with a token whose `approverOid` ≠ caller → 403; valid → raises event once.
- Double-submit same `clientMsgId` → exactly one turn processed (assert via orchestrator dedupe).

### 21.2 Orchestrator replay (`Worker.Tests`)
- Replay determinism: re-running history yields identical decisions (no `UtcNow`/`Guid`/IO in orchestrator).
- Crash mid-`RunAgentTurn` then replay → activity result reused if recorded; re-run cleanly if not (no duplicate Copilot call on recorded result).
- TTL timer fires before next message → instance marks dormant and completes; digest retained.
- Approval path parks and resumes on `approval-{id}`; SLA timer auto-handles no-decision.
- Version pinning: an in-flight `_v1` instance is never dispatched to `_v2` code.

### 21.3 RunAgentTurn (idempotency + rehydration)
- `TryBegin` returns `AlreadyDone` on retry → no second `SendAndWait`, identical result.
- Session miss → `Create` + digest priming includes facts + recent turns.
- 401 → single refresh + retry; second 401 → `ReLinkRequired`.
- Payload > 200 KB → returned as `PayloadRef.Kind=Blob`; consumer unpacks identical bytes (sha256 match).
- Tokens streamed to Web PubSub group `conv:{id}`; final `AssistantText` equals concatenated stream.

### 21.4 Entities
- `ConversationStateEntity` keeps serialized state well under 800 KB after many turns (it mirrors the SDK checkpoint summary + facts; it does not accumulate full history or tool bodies).
- `IsDuplicate` is true only on the second+ occurrence of a `clientMsgId`.
- `TokenLeaseEntity` serializes two concurrent acquirers; second waits/expires.
- `IdempotencyEntity.Complete` makes subsequent `TryBegin` return `AlreadyDone`.

### 21.5 Telemetry & tool-response audit (F1)
- A turn with 3 tool calls emits 3 `ToolInvocation`s in `TurnTelemetry`, each with name, duration, success, and (for large bodies) an `AuditBlobUri`.
- `TurnTelemetry` carries `apiEndpoint` (from `assistant.usage`) and prompt/completion token counts.
- One OTel trace id spans API -> orchestrator -> activity -> SDK -> tool call (assert end-to-end correlation by the `§15.1` ids).
- Tool responses go to the **observability store only**: assert nothing tool-related is written to `ConversationStateEntity`, and the rehydration prime prompt contains **no** tool-response bodies.
- Large tool bodies land in the audit Blob (sha256-addressed); a known secret pattern is **absent** from the Blob and from logs (redaction).
- `Telemetry__CaptureToolBodies=false` -> only `ToolInvocation` metadata in App Insights, no audit Blob bodies written.

### 21.6 Compaction / context-rot (F2)
- Compaction is CLI-managed (automatic ~80%); the worker sets no thresholds — assert it never invokes a compaction trigger other than the optional `/compact`.
- A `CompactionEvent` is emitted only when a **new** checkpoint file appears in the session workspace — not on every turn.
- When a new checkpoint appears, `RunAgentTurn` reads it and the orchestrator calls `RecordCheckpoint`; `GetDigest().Checkpoint` then equals that summary.
- After eviction, rehydration primes the new session from `[Checkpoint] + [Facts] + [RecentTurns]`; assert the checkpoint block equals the CLI's last checkpoint summary (no independent re-summarization).
- `ConversationStateEntity` never runs its own compaction pass; serialized state stays well under 800 KB.
- `ProactiveCompactBeforePark=true` issues a manual `/compact` before a long park, producing a fresh checkpoint; with it false, no manual compaction occurs.
- Before the first compaction (no checkpoint yet), rehydration uses the envelope `checkpointSummary` fallback + `RecentTurns`.


### 21.7 End-to-end (integration, emulator)
- Run against the **DTS emulator** (local Docker) + CLI emulator: full turn, approval (days simulated via timer fast-forward), hand-off, rehydration.
- Operator can pause/terminate/restart an instance from the dashboard and the system recovers.
- Telemetry assertion: the emulated run produces a queryable end-to-end trace with inner-loop tool spans and at least one `CompactionEvent` under a low threshold.

### 21.8 Turn envelope, fact extraction & profiles (Tier-1)
- A turn returns a schema-valid `TurnEnvelope`; `ParseTurnEnvelope` maps directives, facts, and checkpointSummary.
- Envelope `facts[]` are persisted via `AppendTurn` and appear in `GetDigest().Facts`; no secrets/tool bodies among them.
- `FactExtractionMode.DedicatedPass` issues exactly one extra structured-output call; `Inline` issues none.
- `CheckpointSummarySource=SdkNative` uses the SDK summary when present, else `envelope.CheckpointSummary`; `EnvelopeOnly` always uses the envelope.
- Malformed/missing envelope → whole response becomes `assistant`, `terminal=false`, `facts=[]`, and an `envelope_parse_failed` warning is emitted; the conversation continues.
- (v1) A native `customAgents` delegation to `billing-specialist` uses that agent's `prompt` and only its `tools`; a tool outside the allow-list is denied by `onPreToolUse` (§11.11). (Durable `SpecialistOrchestrator` hand-off is a v2 test.)
- Adding a new persona is a config change (profiles folder) with no orchestrator code change.


### 21.9 Hooks, custom agents & steering (D13/D14)
- `onPreToolUse` denies an out-of-allow-list tool; a high-impact mutating tool is denied in-session and surfaces a `needsApproval` directive (never blocks the hook for the approval).
- `onPostToolUse` redacts a known secret pattern from a tool result before it reaches context/audit; the audit Blob and logs contain no secret.
- `onUserPromptSubmitted` filters/annotates a prompt-injection probe; `onSessionStart` injects the rehydration context via `additionalContext` (not by mutating the user prompt).
- A profile maps to a native `customAgents` entry; an in-turn delegation emits `subagent.selected/started/completed` events that appear in the trace (§15.6).
- `POST /steer` injects `mode:"immediate"` into the in-flight turn; `POST /cancel` cancels the running turn (or terminates the conversation) — assert the side-channel signal reaches the activity.
- Hooks never block longer than a short confirmation; a durable approval is always routed through the orchestrator.

### 21.10 Integration, conversation store & management (§14.4–§14.7, §6.5, §5.1)
- **HTTP resilience (§14.4):** an outbound call retries per the standard resilience handler and trips the circuit breaker after the configured failure ratio; a request to a non-allow-listed host fails fast; `traceparent` + `Idempotency-Key` headers are attached.
- **Secrets (§14.5):** `ISecretProvider` returns a Key Vault secret, caches it for the TTL, and never logs the value; `ITokenBroker` continues to own per-`oid` GitHub tokens.
- **Business blob (§14.6):** `IBlobStore` put/get round-trips an artifact; `GetReadSasAsync` yields a time-limited read URL; the artifacts container is separate from `payloads`/`audit`.
- **Webhook ingress (§6.5):** a valid HMAC + in-window timestamp raises exactly one event; a bad/expired signature → 401; a replayed delivery id is de-duplicated (no second wake).
- **Conversation store (§14.7):** `PersistTranscript` upserts user+assistant `MessageRecord`s idempotently (repeated `Id` → one doc); tool bodies are never written; large text is stored as a `PayloadRef`; `ListAsync` returns only the owner's items.
- **Management API (§5.1):** `GET /conversations` is paginated and owner-scoped; `GET /conversations/{id}/messages` paginates the transcript; `PATCH` sets a title; `DELETE` (soft) removes entity + Cosmos docs + CLI session + payload blobs and is idempotent; `purge:true` additionally triggers the GDPR hard-purge (Appendix C).

---

## 22. Agent governance (repository constitution)

This spec is generated and maintained by AI agents (GitHub Copilot coding agent / CLI / VS Code). The repo is made **agent-aware** by the `agent-governance/` scaffold, which encodes a **constitution across all stages** — code review, security review, test coverage, and docs-in-PR.

- **Constitution (non-negotiable):** `.specify/memory/constitution.md` — the invariants from this spec (orchestrator determinism §8.2; model-never-knows-DTS §1; token-in-memory-only §16; idempotent mutations §9.3; audit-only tool responses §15.4). It trumps all prompts.
- **Guidance layer (agents follow):** `AGENTS.md`, `.github/copilot-instructions.md`, path-scoped `.github/instructions/*.instructions.md`, personas `.github/agents/{test,docs,security}-agent.md`, and the code-review checklist `.github/skills/code-review/SKILL.md`.
- **Enforcement layer (blocks merge — agents propose, rulesets enforce):** `.github/workflows/ci.yml` (build + **coverage gate** + format + docs-drift), `codeql.yml` (security), `CODEOWNERS`, the PR template, and a branch ruleset on `main`. Copilot code review is advisory (a non-blocking Comment), so the gate is rulesets + required checks.
- **Agent environment:** `.github/workflows/copilot-setup-steps.yml` pre-installs the .NET 10 SDK so the coding agent builds first-try.

See `agent-governance/README.md` for the file-to-path map and the one-time org/enterprise setup (enable agents + auto code review ruleset + branch protection + GHAS).

---

## Appendix A — Companion artifacts
- `durable-agent-architecture.html` — full visual component diagram (every layer + DTS dashboard).
- `durable-agent-implementation-plan.md` — ordered GitHub Copilot CLI prompts to generate the whole solution, phase by phase, from this spec.
- `agent-governance/` — agent-aware repository scaffold (constitution, AGENTS.md, Copilot instructions, path/persona instructions, code-review skill, CI + CodeQL + coverage gate, CODEOWNERS, PR template). See §22.
- This spec is the source of truth for behavior; the diagram is the source of truth for topology.

## Appendix B — Glossary
- **Inner loop** — Copilot CLI's model↔tool cycle inside one `sendAndWait`.
- **Outer loop** — the durable orchestration plan (turns, waits, approvals, hand-offs).
- **Task hub** — DTS state partition; one per environment.
- **PayloadRef** — inline-or-blob envelope for crossing the 1 MB DTS boundary.
- **Digest** — structured conversation memory used to rehydrate an evicted session.

## Appendix C — Open items (v1 scope boundary)
Tracked gaps deliberately **not** closed in v1. Severity: 🔴 close before prod · 🟡 close opportunistically · 🟢 v2.

| Item | Sev | Why deferred / note | SDK signal available |
|---|---|---|---|
| **Rate-limiting / 429 backoff / per-user concurrency** | 🔴 | Only GitHub 401 is handled; model/Copilot 429 + GitHub secondary limits need backoff + a per-`oid` in-flight cap. | `session.error` `errorType:"rate_limit"`; `assistant.usage.quotaSnapshots` |
| **Token / cost budgets + runaway guard** | 🔴 | No per-conversation/user token or premium-request cap; no `MaxToolCallsPerTurn` / `MaxTurns` brake. | `assistant.usage.cost`; `session.shutdown.totalPremiumRequests` |
| **GDPR / data-deletion flow** | 🔴 | User-facing `DELETE /conversations/{id}` + soft-delete is now specified (§5.1) across entity + Cosmos docs (§14.7) + CLI session + payload blobs; the **hard-purge** (audit blobs + App Insights purge) remains to implement (plan Phase 13c). | `client.DeleteSessionAsync` |
| **SLA escalation path** | 🟡 | §8.4 SLA timer says "escalate/auto-reject" but neither is implemented (backup approver? auto-reject + notify?). | — |
| **Entity-state schema migration** | 🟡 | `ConversationState` evolves; weeks-long instances need a versioned-state migration story distinct from orchestrator versioning. | — |
| **Steering/cancel delivery reliability** | 🟡 | Side-channel is best-effort; if the activity isn't mid-turn the signal is dropped (acceptable, documented §11.12). | `abort` event |
| **Multi-region / DR** | 🟢 | DTS/App Insights/Azure Files are single-region; BCP out of v1 scope. | — |
| **Specialist memory + durable hand-off** | 🟢 | Deferred with `SpecialistOrchestrator` to v2 (§8.5). | — |
| **Image input (multimodal)** | 🟢 | Add only if a use-case sends images (§11.13). | `MessageOptions.Attachments` |
