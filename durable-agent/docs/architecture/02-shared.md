---
title: Shared Infrastructure Layer
description: Cross-cutting infrastructure used by every project — secrets, payloads, Cosmos DB, HTTP resilience, telemetry, and the Azure credential strategy.
author: Microsoft
ms.date: 2026-07-17
ms.topic: concept
keywords:
  - shared
  - infrastructure
  - secrets
  - payload store
  - cosmos db
  - http resilience
estimated_reading_time: 12
---

## Purpose

`src/Shared` owns every piece of infrastructure that multiple projects need: the Azure credential, Key Vault access, payload blob I/O, conversation storage, outbound HTTP with resilience, correlation middleware, and telemetry bootstrap.

Every other project (`Api`, `Worker`, `Linking`, `Mcp.Graph`) references `Shared`. Nothing in `Shared` references them back.

## Azure credential strategy

A single `AzureCredential` (`TokenCredential`) is injected into every Azure SDK client — Blob, Key Vault, Cosmos DB, App Configuration, DTS, Web PubSub, App Insights.

| Environment | Credential |
|---|---|
| Production (Azure) | `new ManagedIdentityCredential(clientId: cfg.Azure.ManagedIdentityClientId)` — UAMI pinned by client ID so the correct identity is selected when a Container App has more than one attached. |
| Local / Development | `new DefaultAzureCredential()` — chains the developer's Azure CLI or Visual Studio sign-in. |

Selection is by `ASPNETCORE_ENVIRONMENT`. There are no connection strings or secret-based credentials for Azure services anywhere in the codebase.

## Components

### ISecretProvider — Key Vault with in-memory cache

All non-user secrets (webhook signing keys, external API keys, HMAC signing key) flow through a single interface:

```csharp
public interface ISecretProvider {
    Task<string> GetAsync(string name, CancellationToken ct);
    Task<string> GetRequiredAsync(string name, CancellationToken ct);
}
```

The implementation reads directly from Key Vault via `SecretClient` + the shared `AzureCredential`. Values are cached in memory with a standard eviction TTL (`Secrets:CacheTtlSeconds`, default 300 s) and a jittered background refresh to avoid thundering-herd on expiry.

Secret names always come from `SecretNames` constants (in `Contracts`). Raw string literals for secret names are rejected at review.

### ITokenBroker — per-user GitHub token lifecycle

Per-user GitHub OAuth tokens have their own interface because they carry additional semantics: expiry awareness, serialized refresh via `TokenLeaseEntity`, and the `ReLinkRequiredException` escape hatch.

```csharp
public interface ITokenBroker {
    Task<string> GetUsableTokenAsync(string oid, CancellationToken ct);
}
```

The implementation:

1. Reads `gh-exp-{oid}` from Key Vault. If `> now + 2 min`, returns the cached token.
2. Acquires `TokenLeaseEntity[oid]` to serialize refresh across concurrent turns for the same user.
3. Inside the lease: re-checks expiry (double-check), exchanges the refresh token at GitHub, writes new secrets to Key Vault, releases the lease.
4. On `invalid_grant` from GitHub, throws `ReLinkRequiredException` — surfaces to the user as a "re-link GitHub account" turn.

The raw GitHub token is never logged, never placed in DTS inputs, never in entity state.

### IPayloadStore — DTS boundary envelope

```csharp
public interface IPayloadStore {
    Task<PayloadRef> PackAsync(string content, string contentType, CancellationToken ct);
    Task<string> UnpackAsync(PayloadRef pref, CancellationToken ct);
}
```

`PackAsync` writes inline if `content.Length ≤ Payload__InlineMaxBytes` (default 200 KB); otherwise it uploads to the `payloads` Blob container (sha256-addressed, MI auth) and returns a `PayloadRef` with `Kind = Blob`. `UnpackAsync` reads the Blob when needed.

The sha256 address gives deduplication for free: the same content bytes produce the same blob name.

### IBlobStore — business artifact storage

`IPayloadStore` is a DTS-boundary envelope (sha256-addressed, tied to conversation TTL). Business artifacts — documents a turn reads or produces — use a separate path-addressed store:

```csharp
public interface IBlobStore {
    Task<string> PutAsync(string container, string path, Stream content, string contentType, CancellationToken ct);
    Task<Stream> GetAsync(string container, string path, CancellationToken ct);
    Task<Uri> GetReadSasAsync(string container, string path, TimeSpan ttl, CancellationToken ct);
    Task DeleteAsync(string container, string path, CancellationToken ct);
}
```

Paths are human-meaningful (e.g. `artifacts/{conversationId}/{turnId}/{name}`). Large artifacts travel across DTS boundaries as a `PayloadRef` pointer — the bytes stay in Blob; the pointer travels.

### IConversationStore + ITranscriptStore — Cosmos DB

These are the display and history interfaces — separate from the `ConversationStateEntity` (rehydration) in the Worker. This is a deliberate CQRS split:

* `ConversationStateEntity` = write/rehydration model (trimmed, structured, lives in DTS)
* Cosmos = read/history model (complete, verbatim, queried by the API)

```csharp
public interface IConversationStore { // `conversations` container, PK = /ownerOid
    Task UpsertAsync(ConversationSummary c, CancellationToken ct);
    Task<ConversationSummary?> GetAsync(string ownerOid, string conversationId, CancellationToken ct);
    Task<Page<ConversationSummary>> ListAsync(string ownerOid, string? cursor, int limit, CancellationToken ct);
    Task DeleteAsync(string ownerOid, string conversationId, CancellationToken ct);
}

public interface ITranscriptStore { // `messages` container, PK = /conversationId
    Task AppendAsync(MessageRecord m, CancellationToken ct);         // Id = "{turnId}-{role}" → idempotent upsert
    Task<Page<MessageRecord>> ReadAsync(string conversationId, string? cursor, int limit, CancellationToken ct);
    Task DeleteConversationAsync(string conversationId, CancellationToken ct);
}
```

`AppendAsync` upserts on `Id = "{turnId}-{role}"` so at-least-once activity retries do not create duplicate messages.

The `conversations` container partition key `/ownerOid` means "list my conversations" is a single-partition query. The `messages` container partition key `/conversationId` means paginating a full transcript is a single-partition query.

### CorrelationMiddleware and worker telemetry initializer

Every log entry, span, and metric must carry `conversationId`, `instanceId`, `oid`, `turnId`, and (inside activities) `sessionId`.

The API achieves this with a request middleware that reads these values from the request context and adds them as `Activity` tags. The Worker achieves it with an `ITelemetryInitializer` that stamps the same tags on every outgoing OTel span. Activities propagate the values explicitly through their typed inputs.

No component may emit telemetry without these tags where they are applicable. This rule is enforced in code review.

### Outbound HTTP — typed clients with resilience

All outbound HTTP uses `IHttpClientFactory` with named/typed clients. `new HttpClient()` is never used.

Each client is registered with:

* `AddStandardResilienceHandler()` — total-request timeout, per-attempt timeout, bounded exponential retry with jitter (idempotent verbs only), circuit breaker. Defaults bind from `Http__StandardResilience__*` configuration.
* A `DelegatingHandler` that injects the W3C `traceparent`/`tracestate` from `Activity.Current` plus mandatory correlation IDs as headers.
* For mutating calls: forwards the `idempotencyKey` as an `Idempotency-Key` header so downstream services can dedupe.
* Auth handler: Azure targets use the shared `AzureCredential`; external targets attach a secret from `ISecretProvider`.
* Egress allow-list: each client is pinned to a set of allowed hosts (`Http__EgressAllowList`). Calls to non-listed hosts fail fast.

The activity-level retry policy (in `StdRetry`) is the durable backstop. Transport resilience covers a single call inside one activity execution — keep transport retries short so DTS owns long-horizon retry.

### Azure App Configuration provider

Non-secret settings are loaded from Azure App Configuration, not scattered as raw environment variables. The provider is added at host startup with MI authentication (`UseAzureAppConfiguration`), per-environment labels (selected from `ASPNETCORE_ENVIRONMENT`), and a sentinel-key refresh for `IOptionsMonitor<T>` hot reload.

Secrets are **not** in App Configuration. They are read directly from Key Vault by `ISecretProvider`. There are no Key Vault references in App Configuration.

### OpenTelemetry bootstrap

The telemetry bootstrap registers:

* `AddSource("Microsoft.DurableTask")` — DTS activity and orchestration spans.
* `AddSource("<Copilot SDK ActivitySource>")` — model call and per-tool spans.
* `UseAzureMonitor()` — direct export to Application Insights (workspace-based Log Analytics).

The two sources share one `TracerProvider` and export to the same App Insights resource. This is what makes a single end-to-end trace visible across the orchestration, activity, and Copilot tool spans.

## Component interaction diagram

```mermaid
flowchart LR
    API["Api / Worker"] -->|reads secrets| SP["ISecretProvider<br/>(Key Vault + cache)"]
    API -->|user tokens| TB["ITokenBroker<br/>(Key Vault + lease)"]
    API -->|pack/unpack| PS["IPayloadStore<br/>(Blob payloads/)"]
    API -->|artifacts| BS["IBlobStore<br/>(Blob artifacts/)"]
    API -->|history| CS["IConversationStore<br/>(Cosmos conversations)"]
    API -->|transcript| TS["ITranscriptStore<br/>(Cosmos messages)"]
    API -->|outbound calls| HC["TypedHttpClients<br/>(resilience + egress)"]
    API -->|spans/logs| OT["OTel / App Insights"]
    SP --> KV["Azure Key Vault"]
    TB --> KV
    PS --> BL["Azure Blob Storage"]
    BS --> BL
    CS --> CDB["Azure Cosmos DB"]
    TS --> CDB
```

## Security aspects

* **No connection strings.** Every Azure client uses the shared Managed Identity credential. There are no embedded credentials anywhere.
* **Secret isolation.** `ISecretProvider` never logs values. The in-memory cache prevents Key Vault being called on every request, which would surface secrets in rate-limit headers or logs.
* **Token isolation.** `ITokenBroker` ensures the GitHub token lives only in activity-local memory. It never enters DTS inputs, entity state, `customStatus`, or logs. Only the user's `oid` (non-PII stable identifier) crosses DTS boundaries.
* **Egress control.** The typed-client egress allow-list ensures the Worker cannot make arbitrary outbound calls. An outbound call to an unlisted host fails fast without attempting the connection.
* **Idempotency propagation.** The `Idempotency-Key` header propagated by the HTTP handler means a retried activity does not cause a duplicate side-effect downstream.
* **Cosmos ownership.** `IConversationStore.GetAsync` takes both `ownerOid` and `conversationId` — ownership is checked at the storage layer, not only at the API layer.

## See also

* [Contracts](01-contracts.md) — types consumed by these interfaces
* [API layer](03-api.md) — registers and uses `IConversationStore`, `IPayloadStore`
* [Activities](06-activities.md) — registers and uses `IPayloadStore`, `ITokenBroker`, `IBlobStore`, `ITranscriptStore`
* [Observability](11-observability.md) — what the OTel bootstrap produces
