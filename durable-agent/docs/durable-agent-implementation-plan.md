# Durable Agent — Implementation Plan (GitHub Copilot CLI prompts)

> **Companion to `durable-agent-spec.md`.** A phase-by-phase, dependency-ordered sequence of **copy-paste prompts** for the GitHub Copilot CLI. Run them in order; each builds on the artifacts of the prior phase. Every prompt cites the exact spec sections and the acceptance criteria that define "done".
>
> **Stack:** C# / **.NET 10** · `Microsoft.DurableTask` SDK (Durable Task Scheduler backend) · GitHub Copilot .NET SDK · Azure Container Apps · Bicep.

## How to use this file

1. Open the GitHub Copilot CLI **at the repo root**, with `durable-agent-spec.md` present (e.g. under `docs/`).
2. Work **one phase at a time, top to bottom**. Paste the prompt verbatim; review the diff; run the phase's **Verify** step before moving on.
3. Each prompt is self-contained but assumes the spec file is readable by the agent. If the agent can't see it, prepend: *"Read `docs/durable-agent-spec.md` first."*
4. **Golden rules to repeat to the agent when it drifts:**
   - Orchestrators are **deterministic** — no `DateTime.UtcNow`/`Guid.NewGuid()`/I/O/`Task.Delay`; use `ctx.*` (spec §8.2, §21.2).
   - The model never knows DTS exists; DTS never sees a tool call (spec §1 invariant).
   - Per-user GitHub token only ever lives in activity-local memory (spec §16).
   - Target **.NET 10**; nullable enabled; `record` types; `System.Text.Json` camelCase.

## Build-order overview

| Phase | Project / area | Spec | Depends on |
|---|---|---|---|
| 0 | Solution scaffold + CI | §2 | — |
I| 1 | `Contracts` | §3, §4 | 0 |
| 2 | `Shared` (KV/secrets, Blob/PayloadStore, Cosmos store, HTTP+resilience, telemetry, options) | §3.4, §14, §15.1 | 1 |
| 3 | `Worker` — Entities | §9 | 1, 2 |
| 4 | `Worker` — Copilot integration | §11 | 2 |
| 5 | `Worker` — Activities | §10 | 2, 3, 4 |
| 6 | `Worker` — Orchestrators | §8 | 3, 5 |
| 7 | `Linking` | §7 | 2 |
| 8 | `Api` (incl. webhook ingress §6.5 + conversation mgmt §5.1) | §5, §6, §13 | 1, 2 |
| 9 | `Mcp.Graph` (reference MCP) | §12 | 1 |
| 10 | Observability wiring + Grafana | §15 | 2, 8 |
| 11 | Infra (Bicep) | §18, §19 | all |
| 12 | Tests | §21 | all |
| 13 | 🔴 Open items (rate-limit, budgets, GDPR delete) | Appendix C | 5, 6, 8 |

---

## Phase 0 — Solution scaffold

**Prompt**
> Read `docs/durable-agent-spec.md` §2. Create a .NET 10 solution named `DurableAgent` with this exact project layout (§2): `src/Contracts` (classlib, no deps), `src/Shared` (classlib), `src/Api` (ASP.NET Core minimal API), `src/Linking` (classlib), `src/Worker` (worker service hosting the Durable Task worker), `src/Mcp.Graph` (console/host), and `tests/Worker.Tests` + `tests/Api.Tests` (xUnit). Set `<TargetFramework>net10.0</TargetFramework>`, `<Nullable>enable</Nullable>`, `<ImplicitUsings>enable</ImplicitUsings>` everywhere. Folders/projects use the short domain name (no product prefix); set `<RootNamespace>DurableAgent.<Folder></RootNamespace>` and `<AssemblyName>DurableAgent.<Folder></AssemblyName>` on each project (e.g. folder `Worker` → `DurableAgent.Worker`) so namespace/assembly identity stays qualified (§2). Wire the project dependency rule from §2 (Contracts depends on nothing; Api/Worker/Linking/Mcp depend on Contracts + Shared; nothing depends on Api). Add `Directory.Packages.props` for central package management. Add an `azure.yaml` placeholder and an empty `infra/` folder. Do not add business logic yet.

**Verify:** `dotnet build` succeeds; project references match §2; all TFMs are `net10.0`.

---

## Phase 1 — `Contracts`

**Prompt**
> Using `docs/durable-agent-spec.md` §3 and §4, implement all shared contracts in `src/Contracts` as `record` types with `System.Text.Json` (camelCase). Include exactly: `PayloadRef`+`PayloadKind` (§4.1); `AgentInput`, `UserMessage`, `TurnRequest`, `TurnResult` (§4.2 — note `AgentInput.Persona` default `"base"`, and `TurnResult` carries `Facts`, `CheckpointId`, `CheckpointTitle`, `CheckpointSummary`); `ApprovalRequest`, `ApprovalDecision` (§4.3 — `ApprovalRequest` carries `ToolName`+`Args`); `TurnRecord`, `MemoryFact`, `CheckpointMirror`, `ConversationDigest` (§4.4); `ToolInvocation`, `TurnTelemetry` (§4.5); `CompactionPolicy`, `CompactionEvent` (§4.6); `TurnEnvelope`, `DirectiveBlock`, `AgentProfile`, `FactExtractionMode` (§4.7); `OpResult` (§4.8). Add `OrchestratorVersions.Current = "v1"` (§3.2), the RFC 7807 error shape (§3.3), and the `ConfigKeys` (every §18 setting name, `IConfiguration` path form) + `SecretNames` (Key Vault secret names + per-`oid`/per-source builders) constant classes (§3.7). No behavior — types + constants only.

**Verify:** builds; every contract in §4 present; field names match exactly (a code-gen consumer depends on them).

---

## Phase 2 — `Shared`

**Prompt**
> Using `docs/durable-agent-spec.md` §14 and §15.1, implement cross-cutting infrastructure in `src/Shared`: (0) a shared `AzureCredential` `TokenCredential` (§3.6 — in **prod** `new ManagedIdentityCredential(clientId: Azure__ManagedIdentityClientId)`; **local** `new DefaultAzureCredential()`, selected by `ASPNETCORE_ENVIRONMENT`) injected into every Azure SDK client and the App Configuration provider; (1) `IPayloadStore`/`PayloadStore` (§14.3 — inline ≤ `Payload__InlineMaxBytes` else upload to Blob `payloads/`, sha256-addressed, MI auth via the shared `AzureCredential`); (2) `ITokenBroker` skeleton (§7.3 — Key Vault read/refresh with the `TokenLeaseEntity` hook left as an interface call); (3) `CorrelationMiddleware` + a worker `ITelemetryInitializer` that stamp `conversationId`/`instanceId`/`oid`/`turnId`/`sessionId` on every span/log/metric (§3.4, §15.1); (4) options classes bound via `IOptions<T>` from **Azure App Configuration** (§14.8 — `builder.Configuration.AddAzureAppConfiguration(...)` with MI/`DefaultAzureCredential`, per-env label from `ASPNETCORE_ENVIRONMENT`, Key Vault reference resolution, and sentinel-key `IOptionsMonitor<T>` refresh), with Container Apps env vars as bootstrap/overrides; (5) Azure Monitor OpenTelemetry Distro bootstrap (`UseAzureMonitor`) registering `Microsoft.DurableTask` + the Copilot ActivitySource (§15.5/§15.6); (6) **outbound HTTP** (§14.4) — typed `HttpClient`s via `IHttpClientFactory`, each with `AddStandardResilienceHandler()` (timeouts/retry/circuit-breaker from `Http__*`), a `DelegatingHandler` that propagates the W3C `traceparent` + correlation ids and forwards the `Idempotency-Key`, `DefaultAzureCredential`/`ISecretProvider` auth handlers, and an egress allow-list (`Http__EgressAllowList`); (7) `ISecretProvider` (§14.5 — reads secrets **directly** from Key Vault via `SecretClient` + the shared `AzureCredential`, **in-memory cache with standard eviction** (`Secrets:CacheTtlSeconds`), never logs; **no Key Vault references**; secret names from `SecretNames` (§3.7); `ITokenBroker` layers on top); (8) `IBlobStore` (§14.6 — path-addressed business-artifact I/O with `GetReadSasAsync`, container `Blob__ArtifactsContainer`, distinct from `IPayloadStore`); (9) `IConversationStore` + `ITranscriptStore` (§14.7 — Cosmos DB via MI/`DefaultAzureCredential`: `conversations` PK `/ownerOid` for ownership+list+metadata, `messages` PK `/conversationId` for the transcript; `Id = "{turnId}-{role}"` for idempotent upsert; large text → `PayloadRef` to Blob; TTL `Cosmos__TranscriptTtlDays`). Use Managed Identity everywhere; never log secret values; never `new HttpClient()`.

**Verify:** builds; `PackAsync`/`UnpackAsync` round-trip a >200 KB string to Blob and back (sha256 match); options bind from env; a typed client rejects a non-allow-listed host and attaches `traceparent` + `Idempotency-Key`; `ISecretProvider` reads a Key Vault secret and caches it; `IBlobStore` put/get round-trips a business artifact; `ITranscriptStore.AppendAsync` is idempotent on a repeated `Id` and `IConversationStore.ListAsync` returns only the owner's items.

---

## Phase 3 — Entities (`Worker/Entities`)

**Prompt**
> Using `docs/durable-agent-spec.md` §9 (and §9.1.1), implement the Durable Task entities in `src/Worker/Entities`: `ConversationStateEntity` (§9.1 — state with a **bounded** `SeenClientMsgIds` ring of ~200; ops `NextTurnIndex`, `IsDuplicate`, `GetDigest`, `AppendTurn`, `RecordCheckpoint`, `MarkDormant`; no independent compaction; keep serialized state under `Entity__MaxStateBytes`); `TokenLeaseEntity` (§9.2); `IdempotencyEntity` (§9.3); `ApprovalRegistryEntity` (§9.4). `AppendTurn` stores `TurnRecord` + merges `MemoryFact`s (never tool bodies). `RecordCheckpoint` replaces the single latest `CheckpointMirror`. Generate xUnit tests from §21.4.

**Verify:** `dotnet test tests/Worker.Tests` green for §21.4; state stays < 800 KB after a many-turn simulation.

---

## Phase 4 — Copilot integration (`Worker/Copilot`)

**Prompt**
> Using `docs/durable-agent-spec.md` §11, implement the Copilot integration in `src/Worker/Copilot`: (1) `ICopilotClientFactory` returning one **`mode:"empty"`** client per replica via `RuntimeConnection.ForUri` (§11.2), with `conversationId` affinity as a warm-cache optimization only; (2) a session manager (§11.3) that `ResumeSessionAsync` then falls back to `CreateSessionAsync(new SessionConfig{ SessionId, Model, GitHubToken, AvailableTools=profile.AllowedTools, SystemPrompt, customAgents=profiles, agent=persona, hooks, streaming:true, InfiniteSessions=new{Enabled=true, BackgroundCompactionThreshold=cfg} })` and primes an evicted session from the digest via `onSessionStart additionalContext`; (3) `CopilotTelemetryListener` (§11.4) — OTel spans + `assistant.usage`; metadata only (bodies are captured by `onPostToolUse`); subscribes to `session.compaction_start/complete` (§11.5); (4) the **session hooks** (§11.11): `onPreToolUse` (allow-list + deny high-impact → capture exact tool call for durable approval, §8.4/§11.11.1), `onPostToolUse` (redact + audit-blob the result), `onUserPromptSubmitted` (input guards), `onErrorOccurred`/`onPostToolUseFailure`; (5) `ParseTurnEnvelope` for the §11.6 structured-output schema with the malformed-envelope fallback. Honor §11.11.1: never block a hook for a durable approval.

**Verify:** builds; a unit test asserts `onPreToolUse` denies an out-of-allow-list tool and captures a high-impact tool call; `ParseTurnEnvelope` handles a malformed envelope per §11.6.

---

## Phase 5 — Activities (`Worker/Activities`)

**Prompt**
> Using `docs/durable-agent-spec.md` §10, implement the activities in `src/Worker/Activities`: `RunAgentTurn` (§10.1 — follow steps 1–14 exactly: idempotency begin; token fetch; unpack; client/session; register telemetry+compaction+hooks; resume/create+prime; stream `assistant.message_delta` to Web PubSub; `SendAndWaitAsync`; parse envelope; capture checkpoint-if-any; emit `TurnTelemetry`; build `TurnResult`; idempotency complete; 401→refresh-once→`ReLinkRequired`); `NotifyApprover` (§10.2); `ExecuteApprovedAction` (§10.3, idempotent); `PersistArtifact` (§10.4); `RefreshGitHubToken` (§10.5); `EmitTelemetry` (§10.6); and **`IToolInvoker`** (§10.7 — out-of-session tool execution for approved actions, with idempotency key); and **`PersistTranscript`** (§10.8 — idempotent upsert of the turn's user+assistant `MessageRecord`s to Cosmos `§14.7`, called by the orchestrator after `AppendTurn`). All outbound HTTP (`NotifyApprover`, `IToolInvoker`, `ExecuteApprovedAction`) uses the typed `IHttpClientFactory` clients with the standard resilience handler (§14.4) — never `new HttpClient()`. Generate xUnit tests from §21.3 and §21.5.

**Verify:** §21.3 + §21.5 green; a retried `RunAgentTurn` makes no second `SendAndWait` (idempotency); tool bodies never written to the entity.

---

## Phase 6 — Orchestrators (`Worker/Orchestrators`)

**Prompt**
> Using `docs/durable-agent-spec.md` §8, implement an abstract `BaseOrchestrator` (§8.1 — **pure deterministic helpers only**: `StateId`, `BuildTurnRequest`, `PackInline`/`PackDigest`; no durable calls) and the concrete `AgentOrchestrator_v1 : BaseOrchestrator` in `src/Worker/Orchestrators` exactly as §8.2 (TTL-vs-message race, dedupe, NextTurnIndex, GetDigest, `RunAgentTurn`, SetCustomStatus, AppendTurn, RecordCheckpoint-if-checkpoint, approval branch, followup timer, terminal). Keep the durable call sequence (`RunAsync`, `HandleApproval`, `SeedFollowupTurn`) in the concrete version — frozen once live (never in the base). Implement the durable approval gate `HandleApproval` + `SeedFollowupTurn` (§8.4 / C0) — capture-driven approval, orchestrator `WaitForExternalEvent`, `ExecuteApprovedAction` via `IToolInvoker`, then **re-enter** a system-seeded turn with the result. **Do not** implement `SpecialistOrchestrator`/`handoffTo` (v2, §8.5). Enforce determinism (§8.2 rules). Register the worker host. Generate the replay tests from §21.2.

**Verify:** §21.2 green (replay determinism; crash-mid-activity reuse; version pinning); approval path parks and resumes; post-approval result seeds a follow-up turn.

---

## Phase 7 — `Linking`

**Prompt**
> Using `docs/durable-agent-spec.md` §7, implement the GitHub OAuth web-flow in `src/Linking`: `/link/github/start` (PKCE + signed `state`, §7.1), `/link/github/callback` (token exchange + Key Vault persist `gh-token/refresh/exp-{oid}`, §7.2), `ITokenBroker` full implementation with the `TokenLeaseEntity` serialization (§7.3), and the signed approval-token format (§7.4). Enumerate the least-privilege GitHub scopes in config (`GitHub__Scopes`). Never place raw tokens in inputs/status/entity/logs.

**Verify:** builds; a unit test round-trips `state` sign/verify and rejects tampering; broker returns a cached token when not near expiry.

---

## Phase 8 — `Api`

**Prompt**
> Using `docs/durable-agent-spec.md` §5, §6, §13, implement the ASP.NET Core minimal API in `src/Api`: all routes in the §5 table including `/conversations`, `/chat`, `/conversations/{id}/steer`, `/conversations/{id}/cancel`, `/approvals/{approvalId}`, `/conversations/{id}` and `/negotiate`. Entra JWT auth + ownership middleware (§6.2); `ConversationController`, `ApprovalController` behavior (§6.3); `IConversationStore`/`ITranscriptStore` for ownership + **conversation management** (§5.1 — `GET /conversations` list, `GET /conversations/{id}/messages` transcript, `PATCH /conversations/{id}` rename, `DELETE /conversations/{id}` soft/`purge`), replacing the former `IConversationDirectory`; resume semantics (§5/C7). Add **webhook ingress** `POST /webhooks/{source}` (§6.5) — **not** Entra-authenticated: verify the per-source HMAC signature (`webhook-sign-{source}` via `ISecretProvider`) within the `Webhook__SignatureToleranceSeconds` replay window, dedupe the delivery id via `IdempotencyEntity`, map to a `conversationId`, `RaiseEvent`, and fast-ack `202`. Streaming negotiate + Web PubSub publisher (§13.2 — group `conv:{id}`, the exact `assistant.message_delta`/`session.idle` events) and the steer/cancel side channel `ctrl:{conversationId}` (§11.12 — steer=`Send(immediate)`, cancel=`abort`). RFC 7807 errors (§3.3). Generate tests from §21.1.

**Verify:** §21.1 green (auth, ownership 403, dedupe, resume); `/steer` and `/cancel` reach the activity side channel in an integration test; `/webhooks/{source}` rejects a bad/expired HMAC signature (`401`) and de-duplicates a replayed delivery id; `GET /conversations` returns only the caller's conversations and `GET /conversations/{id}/messages` paginates the transcript.

---

## Phase 9 — `Mcp.Graph` (reference MCP server)

**Prompt**
> Using `docs/durable-agent-spec.md` §12, implement a reference MCP server `src/Mcp.Graph` exposing read-only Microsoft Graph tools (mail/calendar/files) by default; any write tool sets `Mutating=true` and requires approval, and **accepts an idempotency key**. Keep the tool's backing identity ≤ the user's rights (least privilege). This server is attached to the CLI; enforcement is the `onPreToolUse` hook + the `tools` allow-list (§11.8/§11.11), not the server.

**Verify:** server starts; a write tool advertises `mutating=true` and honors an idempotency key.

---

## Phase 10 — Observability wiring + Grafana

**Prompt**
> Using `docs/durable-agent-spec.md` §15 (and the `observability/` companion files), wire end-to-end tracing: register `Microsoft.DurableTask` + the Copilot ActivitySource on one TracerProvider exporting to App Insights via `UseAzureMonitor` (§15.5); flow `Activity.Current` traceparent into the Copilot SDK so tool spans nest under `activity:RunAgentTurn`; write `traceId` + tool summary to `customStatus` (§15.5 pivot); implement `EmitTelemetry` custom events with the §15.1 correlation dimensions; emit the worker metrics the Grafana dashboard expects (`copilot.prompt_tokens`, `copilot.completion_tokens`, `agent_compaction_*`). Confirm the provided `observability/grafana-dashboard-conversation.json` queries match the emitted `customDimensions`.

**Verify:** an emulator run produces one queryable end-to-end trace with inner-loop tool spans (§21.5).

---

## Phase 11 — Infra (Bicep)

**Prompt**
> Using `docs/durable-agent-spec.md` §18 and §19, generate the Bicep modules under `infra/modules/` (`network`, `dts`, `keyvault`, `appconfig`, `storage`, `cosmos`, `webpubsub`, `containerapps`, `monitor`, `observability`, `grafana`) and `infra/main.bicep` composing them. Provision: DTS scheduler (Dedicated SKU) + task hubs; Key Vault (RBAC, soft-delete, purge protection); Azure App Configuration store with per-env labels + Key Vault references + MI `App Configuration Data Reader` (§14.8); Storage (Blob `payloads`/`audit`/`artifacts` + Azure Files share for CLI sessions); Cosmos DB (NoSQL) `agent` DB with `conversations` (PK `/ownerOid`) + `messages` (PK `/conversationId`) containers, autoscale + TTL + MI data-plane RBAC (§14.7); Web PubSub; Container Apps env (VNet-integrated) with `agent-api` (external), `agent-worker`, `copilot-cli` (internal, ≥2 replicas, Files mount, `COPILOT_HOME` + `SessionIdleTimeoutSeconds` on the process), `mcp-graph`; workspace-based App Insights + Azure Managed Grafana (Azure Monitor data source via MSI); Private Endpoints for DTS/KV/Blob/Cosmos/WebPubSub/AppInsights; controlled outbound egress (NAT gateway / Azure Firewall) honoring `Http__EgressAllowList` (§14.4/§16); all the §18 settings via App Configuration / Key Vault refs; **User-Assigned Managed Identities** for `agent-api`/`agent-worker` attached to the Container Apps, with the §18 role assignments targeting those UAMIs (§3.6). Build the `copilot-cli` image from GitHub releases (pin `COPILOT_VERSION`).

**Verify:** `bicep build infra/main.bicep` succeeds; every §18 setting and §19 module is present.

---

## Phase 12 — Tests (consolidate)

**Prompt**
> Using `docs/durable-agent-spec.md` §21 (all of 21.1–21.9), ensure every acceptance criterion has a corresponding xUnit test across `tests/Worker.Tests` and `tests/Api.Tests`, including the end-to-end emulator test (§21.7) against the **DTS emulator** + Copilot CLI emulator, the hooks/custom-agents/steering tests (§21.9), and the turn-envelope/fact-extraction tests (§21.8). Add a CI workflow that runs build + tests on PR.

**Verify:** full `dotnet test` green; §21.7 e2e passes against the emulators.

---

## Phase 13 — 🔴 Open items (close before prod)

Tackle the red items from **Appendix C** of the spec, each as its own prompt:

**13a — Rate-limit / 429 backoff / per-user concurrency**
> Add handling for model/Copilot `session.error errorType:"rate_limit"` and GitHub secondary-rate-limits in `RunAgentTurn` with bounded exponential backoff; add a per-`oid` in-flight cap (`MaxConcurrentTurnsPerOid`). Surface `assistant.usage.quotaSnapshots`. Cite spec Appendix C.

**13b — Token / cost budgets + runaway guard**
> Add `MaxToolCallsPerTurn` and `MaxTurnsPerConversation` guards (enforced in `onPreToolUse` and the orchestrator loop respectively) and a per-conversation token/premium-request budget from `assistant.usage.cost` / `session.shutdown.totalPremiumRequests`. Cite spec Appendix C.

**13c — GDPR data-deletion flow**
> Add `DELETE /conversations/{id}` that, with ownership/authorization, terminates the orchestration, deletes the `ConversationStateEntity`, the CLI session+workspace (`DeleteSessionAsync`), the Cosmos conversation + message docs (§14.7), the payload blobs, and the audit blobs, and submits an App Insights purge. Make it idempotent and auditable. Cite spec §11.9 + Appendix C.

**Verify:** each red item has tests; Appendix C severity for the three 🔴 items is satisfied.

---

## Final acceptance
- All §21 acceptance criteria pass.
- Appendix C 🔴 items closed (Phase 13).
- One end-to-end emulator run demonstrates: a multi-turn conversation, a durable approval (capture → wait → `IToolInvoker` execute → seeded follow-up turn), a 30-min-eviction rehydration, and a queryable unified trace in Grafana.
