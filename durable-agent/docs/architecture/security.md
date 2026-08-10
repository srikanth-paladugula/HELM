---
title: Security Architecture
description: Threat model, challenge-mitigation traceability, per-layer security controls, and residual risks for the durable agent.
author: Microsoft
ms.date: 2026-07-17
ms.topic: concept
keywords:
  - security
  - threat model
  - token leakage
  - blast radius
  - least privilege
  - managed identity
estimated_reading_time: 14
---

## Security posture summary

The system is built around four hard constraints:

1. **No connection strings or embedded credentials.** Every service-to-service connection uses Managed Identity.
2. **Per-user GitHub tokens never leave the activity.** They are not in DTS inputs, entity state, `customStatus`, or logs. Only the user's `oid` (non-PII) crosses DTS boundaries.
3. **High-impact tools never run autonomously.** The `onPreToolUse` hook denies them; a durable human approval is required before `ExecuteApprovedAction` runs the tool out-of-session.
4. **Tool response bodies are audit-only.** They never enter the rehydration digest, entity state, or model context on subsequent turns.

## Threat model by challenge

### C1 — Orchestrator versioning mid-wait

**Risk:** changing an in-flight orchestrator's call sequence causes replay corruption, which terminates live instances without completing their work.

**Control:** version-suffixed orchestrators (`AgentOrchestrator_v1`). The concrete call sequence is frozen once any instance is live. New behavior ships as `_v2`. Both versions remain registered until `v1` drains via the 14-day TTL. No single edit can corrupt a running instance.

### C2 — Duplicate side-effects on retry

**Risk:** DTS retries activities on transient failures. Without deduplication, a retried `ExecuteApprovedAction` sends a second email, creates a second calendar event, or deletes a file twice.

**Controls:**

* `IdempotencyEntity` with replay-stable keys gates every mutating activity. A retried activity calls `TryBegin` and returns the original result if `AlreadyDone`.
* `clientMsgId` in `UserMessage` deduplicates double-submitted user messages at the orchestrator level before a turn starts.
* `ITranscriptStore.AppendAsync` uses `Id = "{turnId}-{role}"` as the upsert key — retried `PersistTranscript` cannot create duplicate Cosmos documents.
* `IToolInvoker` passes the `idempotencyKey` as an `Idempotency-Key` header downstream, so MCP server backends can deduplicate at their own layer.
* Webhook ingress deduplicates on the provider's delivery ID via `IdempotencyEntity`.

### C3 — Lossy context after CLI eviction

**Risk:** the Copilot CLI evicts idle sessions after 30 minutes. A naive restart from scratch loses conversation context — the model doesn't know what was discussed or what resources were referenced.

**Control:** `ConversationStateEntity` stores a structured `ConversationDigest` — the SDK's latest checkpoint summary, a typed fact store (`MemoryFact`), and the last few verbatim turns. On session recreation, `onSessionStart.additionalContext` primes the new session with `[Checkpoint]+[Facts]+[Recent]`. Typed facts preserve exact resource IDs and decisions that a prose summary would blur.

### C4 — 1 MB DTS message ceiling

**Risk:** conversation prompts, model responses, and digests can exceed the DTS 1 MB message size limit, causing activity inputs and outputs to be dropped.

**Control:** `PayloadRef` is the universal DTS-boundary envelope. `IPayloadStore.PackAsync` uploads anything over 200 KB to Blob and returns a pointer. Consumers call `UnpackAsync`. No large payload ever travels as a raw DTS message.

### C5 — GitHub token expiry and refresh races

**Risk:** two concurrent turns for the same user both see an expiring token. Both attempt to refresh. The second refresh fails (refresh token is single-use) and one turn gets a 401.

**Controls:**

* `TokenLeaseEntity` serializes refresh per `oid`. Only one concurrent refresh attempt proceeds; others wait and return the token the winner wrote.
* 2-minute expiry buffer in `ITokenBroker` ensures the token is still valid when the session uses it, even with minor clock skew.
* On hard `invalid_grant`, the turn ends with a re-link message rather than an unexplained error.

**Token leakage controls (defense in depth):**

* Token is fetched inside `RunAgentTurn` — it never appears in the activity input (`TurnRequest` carries only `oid`).
* Token is never written to `customStatus`, entity state, or logs.
* `CorrelationMiddleware` and the worker telemetry initializer do not tag tokens.
* Key Vault has soft-delete and purge protection; the `Key Vault Secrets User` role is the narrowest read role.

### C6 — Streaming vs replay

**Risk:** if token-stream events were stored in DTS `customStatus`, crash recovery would re-emit every prior token to all connected clients.

**Control:** two delivery planes with different contracts. DTS `customStatus` carries only milestones (turn started, awaiting approval, complete). Token streaming goes over Web PubSub — non-durable, best-effort, per-conversation scoped. Web PubSub access tokens are scoped to `conv:{conversationId}` and expire.

### C7 — Idle instance accumulation

**Risk:** conversations that a user abandons permanently hold DTS instance slots, preventing version drain and accumulating cost.

**Control:** a 14-day TTL timer races every `WaitForExternalEvent("user-message")`. If the timer fires first, `MarkDormant` is called and the instance terminates. The entity's digest is retained for a potential resume. DTS autopurge cleans the instance record after the retention window.

### C8 — CLI single point of failure

**Risk:** one CLI replica going down drops all in-flight sessions. Session state is lost if it lives only on local disk.

**Controls:**

* Min 2 CLI replicas behind the internal Container Apps load balancer.
* Session state persisted on Azure Files (`/root/.copilot/session-state`). Any replica can resume any session — routing is a warm-cache optimization, not a correctness requirement.
* If a session is lost, `RunAgentTurn` falls back to `CreateSession` and primes from the durable digest. The conversation continues.

### C9 — Cross-layer observability gaps

**Risk:** a failure in one layer (e.g., the Copilot tool call) is invisible when looking at DTS metrics, and vice versa. Debugging requires stitching together two separate observability systems.

**Control:** mandatory correlation tags (`conversationId`, `instanceId`, `oid`, `turnId`, `sessionId`) on every span and log. W3C trace context propagated from the API through DTS activities into the Copilot SDK. Both DTS and Copilot `ActivitySource`s registered on the same `TracerProvider` and exporting to the same App Insights workspace. One `operation_Id` query returns the full turn tree.

### C10 — Tool blast radius

**Risk:** the model calls a mutating tool that sends an email, deletes a file, or posts a message without the user reviewing what will happen.

**Controls (layered):**

| Layer | Control |
|---|---|
| Session allow-list | `AgentProfile.AllowedTools` limits what the model can even see |
| `onPreToolUse` hook | Hard deny — tool cannot run in-session at all |
| Durable approval gate | `WaitForExternalEvent` — human click required before execution |
| `ExecuteApprovedAction` idempotency | Approved action can only run once |
| `IToolInvoker` egress allow-list | Tool backend is an allowed host; arbitrary HTTP calls from the worker are blocked |
| MCP server least privilege | Tool uses delegated token scoped to minimum permissions |

**Residual risk:** prompt injection via tool results (a malicious document tells the model to call a tool). Mitigated by `onPostToolUse` redaction and the allow-list, but not eliminated. The approval gate on mutations limits damage from any injection that does reach the model.

## Network security

```mermaid
graph LR
    Internet["Public internet"] -->|HTTPS| FD["Front Door + WAF"]
    FD -->|HTTPS| APIM["API Management"]
    APIM -->|HTTPS| API["agent-api<br/>Container App, external ingress"]
    API -->|VNet internal| Worker["agent-worker"]
    API -->|VNet internal| DTS_PE["DTS Private Endpoint"]
    Worker -->|VNet internal| CLI["copilot-cli"]
    Worker -->|VNet internal| KV_PE["Key Vault PE"]
    Worker -->|VNet internal| Blob_PE["Blob PE"]
    Worker -->|VNet internal| CDB_PE["Cosmos PE"]
    CLI -->|VNet internal| MCP["mcp-graph"]
    CLI -->|GitHub API — egress allow-list| GitHub["GitHub API"]
```

* All Azure service endpoints (DTS, Key Vault, Blob, Cosmos, App Configuration, Web PubSub, App Insights ingestion) are Private Endpoints. No traffic to public Azure endpoints.
* Inbound: only `agent-api` has an external HTTP ingress. Workers and CLI are internal-only.
* Outbound: external calls (GitHub OAuth, Teams notification, tool backends, MCP servers' upstream) exit through a NAT gateway / Azure Firewall. The typed-client `Http__EgressAllowList` is a per-client allow-list enforced in the worker process.
* No implicit egress. A new outbound destination requires both a code change (add it to the allow-list) and an infrastructure change (NAT/Firewall rule).

## Entra ID authentication

* API uses JWT bearer validation against the tenant Entra authority, `aud = API app registration`. Wrong `aud`, wrong tenant, or expired tokens are rejected before the request reaches any handler.
* Approval tokens are HMAC-signed (Key Vault key), binding `approverOid` to the token. An approver who does not match the encoded `oid` is rejected.
* Webhook ingress is HMAC-verified with a per-source key and a timestamp/nonce replay window. It carries no user identity — it can only raise an event on an existing conversation.

## Secret handling rules

| Rule | Implementation |
|---|---|
| No raw GitHub token in DTS inputs | `TurnRequest.Oid` only; token fetched inside activity |
| No token in `customStatus` | Orchestrator writes only `turnId`, `summary`, `awaiting`, `traceId`, tool metadata |
| No token in entity state | `ConversationStateEntity` stores only `TurnRecord`, `MemoryFact`, `CheckpointMirror` |
| No secret names as string literals | All names from `SecretNames` constants; lint rule rejects literals |
| No tool response bodies in entity | `AppendTurn` stores only `UserText` and `AssistantText` |
| Redaction before telemetry | `SecretRedactor` in `onPostToolUse` runs before audit Blob write |

## Data handling and GDPR

`DELETE /conversations/{id}?purge=true` triggers a hard-purge:

1. Terminates the DTS instance.
2. Deletes `ConversationStateEntity`.
3. Deletes the Copilot CLI session and workspace.
4. Deletes Cosmos conversation + message documents.
5. Deletes payload blobs and audit blobs for that conversation.
6. App Insights purge API call for telemetry linked to the conversation.

Soft delete (without `purge`) terminates the instance and marks the Cosmos document as deleted but retains data within the Cosmos TTL window.

## OWASP Top 10 mapping

| OWASP category | Control |
|---|---|
| A01 Broken Access Control | Ownership check at `IConversationStore.GetAsync`; `oid` from validated JWT; approver OID in signed token |
| A02 Cryptographic Failures | HMAC-SHA256 for state/approval tokens; Blob sha256 integrity; Key Vault manages all signing keys; TLS everywhere |
| A03 Injection | `onUserPromptSubmitted` input guardrails; tool allow-list + `onPreToolUse`; approval gate on mutations |
| A04 Insecure Design | Invariant (model never knows DTS); two-plane delivery; CQRS split; least-privilege UAMI roles |
| A05 Security Misconfiguration | No connection strings; Private Endpoints for all services; no public worker ingress; RBAC-only Key Vault |
| A06 Vulnerable and Outdated Components | Pinned `COPILOT_VERSION`; `Directory.Packages.props` central package management; dependency update process |
| A07 Identity and Auth Failures | Entra JWT validation with `aud` + tenant check; PKCE in GitHub OAuth; replay window on webhooks |
| A08 Software and Data Integrity | `PayloadRef.Sha256` integrity on blob round-trips; `IdempotencyEntity` prevents partial writes; Bicep reviewed before deploy |
| A09 Logging and Monitoring Failures | Mandatory correlation tags; unified distributed trace; alerts on failure rate and SLA breach |
| A10 SSRF | Typed-client `Http__EgressAllowList`; no raw URL construction from user input; NAT/Firewall egress control |

## See also

* [API layer](03-api.md) — authentication and ownership checks
* [Linking](04-linking.md) — GitHub OAuth and token leakage controls
* [Entities](05-entities.md) — idempotency and token lease
* [Copilot](08-copilot.md) — session hooks and redaction
* [Infrastructure](12-infra.md) — network and identity
