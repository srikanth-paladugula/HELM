---
title: Storage Architecture
description: Complete overview of the durable agent storage architecture, including durable state, read models, blob stores, secrets, configuration, session state, lifecycle, and data-flow diagrams.
author: Microsoft
ms.date: 2026-07-18
ms.topic: concept
keywords:
  - storage architecture
  - durable state
  - cosmos db
  - blob storage
  - key vault
  - azure files
estimated_reading_time: 12
---

## Purpose

The durable agent stores different classes of data in different systems on purpose. There is no single database that holds everything. The design separates durable workflow state, conversation history, large payloads, business artifacts, secrets, configuration, and CLI session state so each store can enforce the right limits, lifecycle, and security boundary.

This page answers four questions:

* What data exists in the system
* Where each data type is stored
* How data moves between stores during a turn
* What retention, deletion, and security rules apply

## Storage principles

The storage architecture follows these rules throughout the repo:

* Durable Task state is for orchestration and rehydration only, not for full transcripts or large payloads.
* Cosmos DB is the read and history model used by the API, not the source of truth for durable replay.
* Blob Storage is split by purpose: payload offload, business artifacts, and audit bodies are separate containers.
* Secrets are read directly from Key Vault and cached in memory. They are not mirrored into App Configuration.
* Tool request and response bodies are audit-only. They never enter `ConversationStateEntity`, `TurnResult`, or the Cosmos transcript.
* Per-user GitHub OAuth tokens never cross a DTS boundary. Only the user's `oid` does.

## Data placement summary

| Data type | Primary store | Why it lives there | Read by | Must not contain |
| --- | --- | --- | --- | --- |
| Orchestrator progress and entity state | DTS scheduler | Durable replay, timers, approval waits, entity serialization | Worker only | Secrets, full transcripts, tool bodies |
| Rehydration digest | `ConversationStateEntity` in DTS | Small, structured state for session re-priming | Worker only | Large content, old full history |
| Conversation list and transcript | Cosmos DB | API query model for list and message retrieval | API and Worker | Tool bodies, raw secrets |
| Large turn payloads | Blob `payloads` | Avoid DTS and Cosmos size ceilings | Worker and API through `PayloadRef` | Arbitrary long-lived business files |
| Business artifacts | Blob `artifacts` | User-facing files and tool-produced documents | Worker and API | Durable workflow internals |
| Tool audit bodies | Blob `audit` | Compliance and debugging without polluting durable state | Observability workflows and operators | Re-injected model context |
| Non-user secrets | Key Vault | Central secret store with RBAC and purge protection | API, Worker, Linking | Conversation content |
| Per-user GitHub OAuth tokens | Key Vault | User-scoped secret storage with refresh lifecycle | Linking and Worker activities | DTS inputs, logs, custom status |
| Non-secret configuration | App Configuration | Centralized per-environment settings | API and Worker startup/options | Secrets |
| Copilot CLI session workspace | Azure Files | Shared session state across CLI replicas | Copilot CLI fleet | Durable workflow state |

## End-to-end storage map

```mermaid
flowchart LR
    User([User]) --> API[API]
    API --> DTS[DTS instance + entities]
    API --> COS[(Cosmos DB\nconversations + messages)]

    DTS --> ACT[Worker activities]
    ACT --> KV[(Key Vault)]
    ACT --> APP[(App Configuration)]
    ACT --> PLOAD[(Blob payloads)]
    ACT --> ART[(Blob artifacts)]
    ACT --> AUD[(Blob audit)]
    ACT --> COS
    ACT --> FILES[(Azure Files\nCLI session state)]

    subgraph DurablePlane [Durable plane]
        DTS
    end

    subgraph QueryPlane [Query plane]
        COS
    end

    subgraph BlobPlane [Blob plane]
        PLOAD
        ART
        AUD
    end

    subgraph SecretAndConfig [Secret and config plane]
        KV
        APP
    end

    subgraph SessionPlane [Session plane]
        FILES
    end
```

## The storage planes

### Durable plane: DTS instances and entities

The durable plane is the outer control loop. It stores orchestration history, pending timers, external-event waits, and entity state.

In this repo, the most important durable entity is `ConversationStateEntity`. It stores a bounded `ConversationDigest` made of:

* The latest mirrored checkpoint summary
* Typed durable facts
* A small set of recent verbatim turns
* Client-message dedup state

That state is intentionally small. It exists to restart work safely after session eviction or worker restart. It does not exist to serve the full transcript to clients.

> [!IMPORTANT]
> `ConversationStateEntity` is the rehydration model. Cosmos DB is the display model. They serve different consumers and should not be merged conceptually.

### Query plane: Cosmos DB

Cosmos DB stores the API-facing conversation records:

* `conversations` container: one summary record per conversation, partitioned by `/ownerOid`
* `messages` container: transcript records, partitioned by `/conversationId`

This split makes the two dominant API queries single-partition operations:

* List my conversations
* Page the messages for one conversation

Large message bodies do not need to be fully embedded in Cosmos. `MessageRecord.Body` is a `PayloadRef`, so a large assistant reply can resolve to blob-backed content when needed.

### Blob plane: three different blob workloads

Blob Storage is not one bucket for everything. The system uses three distinct containers with different semantics.

#### `payloads`

This container backs `IPayloadStore`. It is the overflow path for data crossing a DTS boundary.

Key properties:

* Used when content exceeds `Payload:InlineMaxBytes`.
* Blob name is the SHA-256 hash of the content.
* The hash gives integrity metadata and natural deduplication.
* The stored value travels through the workflow as a `PayloadRef` pointer, not as raw bytes.

This store exists because DTS messages and entity state must remain small and replay-safe.

#### `artifacts`

This container backs `IBlobStore`. It holds user-facing files and business artifacts, such as documents a turn reads or generates.

Key properties:

* Path-addressed, not hash-addressed
* Human-meaningful paths such as `artifacts/{conversationId}/{turnId}/{name}`
* Read through the worker or via generated read SAS where appropriate

This store is for business content, not workflow plumbing.

#### `audit`

This container holds tool request and response bodies when audit capture is enabled.

Key properties:

* Written by the Copilot `onPostToolUse` hook path
* Referenced by `AuditBlobUri` in telemetry metadata
* Not written to durable state, transcript records, or model memory

This store exists to preserve forensic value without violating the invariant that tool bodies stay out of durable workflow state.

### Secret and configuration plane

Key Vault and App Configuration serve different purposes.

#### Key Vault

Key Vault stores:

* Non-user secrets such as signing keys and external credentials
* Per-user GitHub OAuth tokens, refresh tokens, and expiry metadata

The worker reads secrets directly through `ISecretProvider`, which adds an in-memory TTL cache. It does not rely on App Configuration key references.

#### App Configuration

App Configuration stores non-secret settings such as:

* Endpoints
* retry and resilience settings
* retention and threshold values
* feature and environment configuration

This gives the system a clean boundary: secret material stays in Key Vault, runtime settings stay in App Configuration.

### Session plane: Azure Files

The Copilot CLI fleet uses a shared Azure Files mount for session workspace state. This is not durable workflow state and not the canonical conversation history. It exists so multiple CLI replicas can resume the same Copilot session after failover or rescheduling.

If the CLI session is lost, the system recreates it by priming from the durable digest in `ConversationStateEntity`.

## Turn write path

The most important storage flow happens during one conversation turn.

```mermaid
sequenceDiagram
    participant API as API
    participant Orch as Orchestrator
    participant State as ConversationStateEntity
    participant Turn as RunAgentTurn
    participant KV as Key Vault
    participant Files as Azure Files
    participant Blob as Blob payloads/audit
    participant Cosmos as Cosmos DB

    API->>Orch: POST /chat
    Orch->>State: IsDuplicate + NextTurnIndex + GetDigest
    Orch->>Turn: TurnRequest(promptRef, digestRef)
    Turn->>KV: GetUsableTokenAsync(oid)
    Turn->>Blob: Unpack PayloadRef values when blob-backed
    Turn->>Files: Resume or create Copilot session workspace
    Note over Turn: Model/tool execution happens here
    Turn->>Blob: Write audit body if tool capture is enabled
    Turn-->>Orch: TurnResult(assistantRef, summary, facts, checkpoint summary)
    Orch->>State: AppendTurn + RecordCheckpoint
    Orch->>Cosmos: PersistTranscript user + assistant messages
    Orch->>Cosmos: Upsert conversation summary
```

The key point is that one turn writes to multiple stores, but each write has a different purpose:

* DTS entity write: future rehydration and orchestration continuity
* Cosmos write: client-visible conversation history
* Blob payload write: large content offload
* Blob audit write: tool-body retention for observability/compliance
* Azure Files write: live Copilot session continuity

## Rehydration and resume flow

When a worker or CLI session disappears, the system does not rebuild state from Cosmos first. It rebuilds from the durable digest.

```mermaid
flowchart TD
    A[Session missing or evicted] --> B[Worker calls ConversationStateEntity.GetDigest]
    B --> C[Digest contains checkpoint, facts, recent turns]
    C --> D[RunAgentTurn creates new Copilot session]
    D --> E[Prime additionalContext with digest]
    E --> F[Continue turn execution]
```

This is why the entity stores exact facts and recent turns instead of a single prose summary. Rehydration needs compact but precise context.

## Retention and deletion model

Each store has its own lifecycle.

| Store | Lifecycle rule |
| --- | --- |
| DTS instance history | Controlled by scheduler retention and autopurge |
| `ConversationStateEntity` | Retained while the logical conversation remains resumable |
| Cosmos transcript | Container TTL and explicit conversation deletion |
| Blob `payloads` | Tied to conversation lifetime to avoid orphaned large payloads |
| Blob `artifacts` | Business-retention driven, plus explicit purge when required |
| Blob `audit` | Compliance retention policy and GDPR hard-purge path |
| Key Vault secrets | Persist until relink, rotation, or explicit deletion |
| Azure Files session state | Operational lifecycle of CLI sessions, not business retention |

User-initiated delete and GDPR purge are broader than just deleting Cosmos documents. A complete purge path must remove:

* DTS conversation state
* Cosmos summary and transcript records
* payload blobs
* artifact blobs where applicable
* audit blobs where required by the purge mode
* Copilot CLI session workspace

## Security boundaries by store

| Store | Access pattern | Primary control |
| --- | --- | --- |
| DTS scheduler | Worker and API via Managed Identity | Durable Task RBAC |
| Cosmos DB | API and Worker via Managed Identity | Cosmos data-plane RBAC + partition ownership checks |
| Blob containers | Worker and API via Managed Identity | Storage RBAC + private endpoint |
| Key Vault | API, Worker, Linking via Managed Identity | Key Vault RBAC + purge protection |
| App Configuration | API and Worker via Managed Identity | App Configuration data reader role |
| Azure Files | Copilot CLI fleet | Network isolation + storage account controls |

Across all stores, the codebase enforces three especially important negative rules:

* No raw GitHub token in DTS inputs, durable entities, `customStatus`, telemetry, or logs
* No tool request or response body in `ConversationStateEntity` or Cosmos transcript data
* No secret values in App Configuration

## What lives in memory only

Some high-risk data is intentionally never persisted outside tightly scoped process memory:

* The usable GitHub access token during a running activity
* Secret values after retrieval, aside from the `ISecretProvider` in-memory cache
* Live token-stream events sent over Web PubSub

These choices reduce replay risk and durable leakage.

## How the code maps to this design

| Concern | Main code surface |
| --- | --- |
| Payload offload and `PayloadRef` packing | `src/Shared/Payloads/PayloadStore.cs` |
| Artifact blob access | `src/Shared/Blobs/BlobStore.cs` |
| Secret retrieval and caching | `src/Shared/Secrets/KeyVaultSecretProvider.cs` |
| Durable rehydration state | `src/Worker/Entities/ConversationStateEntity.cs` |
| Turn execution and session resume | `src/Worker/Activities/RunAgentTurn.cs` |
| Transcript persistence | `src/Worker/Activities/Activities.cs` and Cosmos store implementations |
| Storage provisioning | `infra/modules/storage.bicep`, `infra/modules/cosmos.bicep`, `infra/modules/keyvault.bicep`, `infra/modules/appconfig.bicep` |

## Related architecture pages

Use this page as the storage overview, then drill into the detailed components:

* [02-shared.md](02-shared.md) for `IPayloadStore`, `IBlobStore`, `ISecretProvider`, and Cosmos abstractions
* [05-entities.md](05-entities.md) for durable conversation state and idempotency entities
* [06-activities.md](06-activities.md) for per-turn storage writes
* [11-observability.md](11-observability.md) for audit-blob behavior and telemetry boundaries
* [12-infra.md](12-infra.md) for Azure resource topology and RBAC
* [security.md](security.md) for the threat model and explicit storage prohibitions
