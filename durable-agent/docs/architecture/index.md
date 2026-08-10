---
title: Durable Agent — Architecture Overview
description: Layer-by-layer documentation for the durable multi-turn AI agent built on GitHub Copilot Chat SDK and Azure Durable Task Scheduler.
author: Microsoft
ms.date: 2026-07-17
ms.topic: overview
keywords:
  - durable agent
  - architecture
  - copilot sdk
  - azure durable task scheduler
estimated_reading_time: 10
---

## What this is

A durable, multi-turn AI agent that combines two runtimes:

* **Inner loop** — GitHub Copilot Chat SDK running a headless Copilot CLI fleet.
* **Outer plan** — Azure Durable Task Scheduler (DTS) providing crash-durable orchestration, human-in-the-loop approvals, and long-horizon conversation state.

Neither runtime exposes the other to the model. The model sees only tools and prompts. DTS sees only activities and entities. This separation is the central invariant the entire design enforces.

## Layer map

```mermaid
graph TD
    U([User / Approver / Webhook])

    subgraph Edge [Edge and auth]
        FD[Front Door + WAF]
        APIM[API Management]
    end

    subgraph ApiLayer [API layer — src/Api]
        EP[Endpoints]
        AUTH[Entra JWT auth + ownership]
        STREAM[Web PubSub negotiate]
    end

    subgraph LinkLayer [Linking — src/Linking]
        GHO[GitHub OAuth web-flow]
        KVS[Key Vault token storage]
    end

    subgraph DtsLayer [Azure Durable Task Scheduler]
        ORCH[Orchestrators]
        ENT[Entities]
        ACT[Activities]
    end

    subgraph CopilotLayer [Copilot CLI fleet — src/Worker/Copilot]
        SESS[Session manager + digest priming]
        HOOKS[Session hooks: allow / deny / redact / audit]
        CLI[Headless CLI replicas x2]
    end

    subgraph McpLayer [MCP tool servers — src/Mcp.*]
        MG[Mcp.Graph — Microsoft Graph]
    end

    subgraph SharedLayer [Shared infrastructure — src/Shared]
        PAY[IPayloadStore — blob offload]
        SEC[ISecretProvider — Key Vault]
        COS[IConversationStore + ITranscriptStore — Cosmos DB]
        TEL[Telemetry — OTel + App Insights]
    end

    subgraph InfraLayer [Infrastructure — infra/]
        BICEP[Bicep modules]
    end

    U --> FD --> APIM --> EP
    EP --> AUTH
    EP --> STREAM
    EP --> ORCH
    GHO --> KVS
    ORCH --> ENT
    ORCH --> ACT
    ACT --> SESS
    SESS --> CLI
    CLI --> HOOKS
    CLI --> MG
    ACT --> PAY
    ACT --> SEC
    ACT --> COS
    ACT --> TEL
    EP --> COS
    EP --> PAY
```

## Projects and their dependencies

```text
Contracts  (no deps)
    ↑
Shared     (→ Contracts)
    ↑
┌───────────────────┐
│ Api     Worker    │   (→ Contracts, Shared)
│ Linking Mcp.Graph │
└───────────────────┘
```

Nothing depends on `Api`. Every project's namespace is `DurableAgent.<Folder>`.

## The invariant

> The model never knows DTS exists. DTS never executes a tool call via the Copilot session.

The one deliberate carve-out is `ExecuteApprovedAction`: a high-impact tool is **denied inside the session** and run **out-of-session** via `IToolInvoker` after explicit human approval. DTS orchestrates the approval wait; the tool runs as an activity. The model only sees the result, fed back as a seeded follow-up turn.

## Layer documentation

| Layer | File | Spec |
| --- | --- | --- |
| Contracts — shared types and constants | [01-contracts.md](01-contracts.md) | §3, §4 |
| Shared — infrastructure and cross-cutting | [02-shared.md](02-shared.md) | §14, §15.1, §3.4 |
| API — HTTP surface and auth | [03-api.md](03-api.md) | §5, §6 |
| Linking — GitHub OAuth and token lifecycle | [04-linking.md](04-linking.md) | §7 |
| Entities — durable state | [05-entities.md](05-entities.md) | §9 |
| Activities — all I/O | [06-activities.md](06-activities.md) | §10 |
| Orchestrators — durable control flow | [07-orchestrators.md](07-orchestrators.md) | §8 |
| Copilot — CLI integration and session management | [08-copilot.md](08-copilot.md) | §11 |
| MCP tool servers | [09-mcp.md](09-mcp.md) | §12 |
| Streaming — Web PubSub | [10-streaming.md](10-streaming.md) | §13 |
| Observability — tracing, metrics, Grafana | [11-observability.md](11-observability.md) | §15 |
| Infrastructure — Bicep and deployment | [12-infra.md](12-infra.md) | §18, §19 |
| Storage architecture — durable state, Cosmos, blobs, Key Vault, Azure Files | [13-storage.md](13-storage.md) | §4.1, §9, §14, §15.4 |
| Security — threat model and controls | [security.md](security.md) | §16, §17 |
| Sequence flows — end-to-end walkthroughs | [flows.md](flows.md) | §20 |

## Key design decisions at a glance

| Decision | Problem it solves |
| --- | --- |
| Side-by-side versioned orchestrators (`_v1`, `_v2`) | In-flight instances replay their recorded history; changing the call sequence mid-flight corrupts replay. New versions ship as new types; old ones drain via TTL. |
| `IdempotencyEntity` with replay-stable keys | Retried activities and double-submitted messages produce exactly one side-effect. |
| `ConversationStateEntity` stores structured facts, not prose | CLI sessions evict after 30 minutes; rehydration from a typed fact store is reliable. A prose blob blurs entity IDs, decisions, and resource handles. |
| `PayloadRef` envelope for every DTS boundary | DTS has a 1 MB message size limit. Anything larger is uploaded to Blob first; only the pointer travels. |
| `TokenLeaseEntity` serializes GitHub token refresh per user | Concurrent turns for the same user avoid racing to refresh with the same refresh token. |
| Two delivery planes: `customStatus` for milestones, Web PubSub for tokens | DTS replay would re-emit all token-stream events. Non-durable Web PubSub carries the live stream; durable `customStatus` carries only checkpoints. |
| TTL timer in the orchestrator loop | Every instance terminates within a bounded window, allowing old orchestrator versions to drain safely. |
| `≥2 CLI replicas + Azure Files` | CLI is a single point of failure; shared session state on Azure Files allows any replica to resume any session. |
| Mandatory correlation tags on every span | Logs, traces, and metrics join on `conversationId + instanceId + turnId + oid` so any turn is fully reconstructable. |
| `onPreToolUse` deny + durable approval gate | High-impact tools never run autonomously. A session hook denies them; the orchestrator runs a durable wait for human approval before `ExecuteApprovedAction` runs the tool out-of-session. |
