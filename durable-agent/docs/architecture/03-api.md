---
title: API Layer
description: ASP.NET Core minimal API surface — endpoints, authentication, authorization, conversation management, and webhook ingress.
author: Microsoft
ms.date: 2026-07-17
ms.topic: concept
keywords:
  - api
  - endpoints
  - authentication
  - authorization
  - webhook
estimated_reading_time: 10
---

## Purpose

`src/Api` is the only public-facing entry point for external clients. It handles Entra ID authentication, ownership authorization, DTS event dispatch, conversation management against Cosmos DB, Web PubSub negotiation, and HMAC-verified webhook ingress.

The API is stateless. It raises DTS events and reads Cosmos state; it does not hold conversation state itself.

## Endpoint surface

All routes are under `/api`. Every route requires a valid Entra bearer token unless noted.

| Method | Route | Purpose |
|---|---|---|
| `POST` | `/conversations` | Start a new conversation (creates DTS instance + Cosmos record). |
| `POST` | `/chat` | Send a user message → `RaiseEvent("user-message")` on the DTS instance. |
| `POST` | `/conversations/{id}/steer` | Redirect an in-flight turn → `RaiseEvent("steer")`. |
| `POST` | `/conversations/{id}/cancel` | Cancel the running turn or terminate the conversation. |
| `POST` | `/approvals/{approvalId}` | Approver decision → `RaiseEvent("approval-{id}")`. |
| `GET` | `/conversations/{id}` | Snapshot of `customStatus` from DTS. |
| `GET` | `/conversations/{id}/negotiate` | Web PubSub client access URL for token streaming. |
| `GET` | `/conversations` | Caller's conversations (paginated, from Cosmos). |
| `GET` | `/conversations/{id}/messages` | Paginated transcript (from Cosmos). |
| `PATCH` | `/conversations/{id}` | Rename. |
| `DELETE` | `/conversations/{id}` | Delete (soft, or `purge:true` for GDPR hard-purge). |
| `POST` | `/link/github/start` | Begin GitHub OAuth web-flow. |
| `GET` | `/link/github/callback` | Complete OAuth, persist tokens. |
| `GET` | `/link/github/status` | Whether the caller has a linked GitHub account. |
| `POST` | `/webhooks/{source}` | HMAC-verified webhook ingress — **no Entra auth**. |

## Authentication and authorization

```mermaid
sequenceDiagram
    participant Client
    participant API
    participant Entra
    participant Cosmos

    Client->>API: Request + Bearer token
    API->>Entra: Validate JWT aud, exp, tenant
    Entra-->>API: oid claim
    API->>Cosmos: GetAsync ownerOid + conversationId
    Cosmos-->>API: ConversationSummary or 404
    API->>API: ownerOid matches oid - else 403
    API-->>Client: Response
```

**Authentication** — JWT bearer, validated against the tenant Entra authority. The `aud` must match the API app registration. Expired or wrong-tenant tokens are rejected.

**Authorization** — the `oid` claim from the validated token is the user key. For any operation on a specific conversation, the API calls `IConversationStore.GetAsync(ownerOid: oid, conversationId)`. If the conversation does not exist or the `ownerOid` does not match, it returns 403.

`GET /conversations` returns only items where `ownerOid == oid` — no cross-user listing is possible.

**Approval authorization** — `/approvals/{id}` uses a different mechanism: the approver does not need to own the conversation, but must match the `ApproverOid` encoded in a signed approval token. The endpoint decodes and verifies the HMAC token, then checks `caller_oid == token.ApproverOid`.

## Endpoint behavior

### Start a conversation

```
1. oid from token; conversationId = "conv-" + guid
2. IConversationStore.UpsertAsync({ conversationId, ownerOid, status: "active", ... })
3. ScheduleNewOrchestrationInstanceAsync("AgentOrchestrator_v1", AgentInput, InstanceId=conversationId)
4. Return 201 { conversationId }
```

The `conversationId` is both the Cosmos document key and the DTS `InstanceId`. They are the same string.

### Send a message

```
1. Ownership check
2. GetInstanceAsync — if terminal/missing, follow resume path (new instance, same conversationId handle)
3. RaiseEventAsync(conversationId, "user-message", UserMessage)
4. Return 202 — do not block
```

The API returns immediately. The answer arrives over the Web PubSub stream. The `clientMsgId` in the event body is forwarded to the orchestrator, which dedupes double-submitted messages.

### Conversation resume

If `POST /chat` arrives for a conversation whose DTS instance is `Completed` or `Terminated` (TTL elapsed), the API starts a **new** DTS instance linked to the same `conversationId` via the entity's `ResumeChainId`. The entity's digest is still present; the new instance primes from it. The client keeps using the same `conversationId` — no change at the call site.

### Approve or reject

```
1. Decode + verify HMAC approval token → (conversationId, approvalId, approverOid)
2. Verify caller oid == approverOid
3. RaiseEventAsync(conversationId, "approval-{approvalId}", ApprovalDecision)
4. Return 200 OpResult
```

### Webhook ingress

`POST /webhooks/{source}` is the only route that bypasses Entra auth. It is a machine-to-machine callback.

Authenticity is established by:

1. Verifying an HMAC signature header against the per-source signing key from `ISecretProvider` (`webhook-sign-{source}`).
2. Checking the timestamp/nonce is within `Webhook__SignatureToleranceSeconds` (default ±5 min) to blunt replay.

Deduplication runs through `IdempotencyEntity` on the provider-supplied delivery ID — at-least-once webhooks never double-wake a turn.

The handler resolves the target `conversationId` from the payload, calls `RaiseEventAsync`, and returns `202` immediately. All real work is durable.

## Streaming negotiation

`GET /conversations/{id}/negotiate` verifies ownership, then returns a Web PubSub client access URL scoped to group `conv:{conversationId}`. The client connects to Web PubSub and receives `assistant.message_delta` events from the running activity. If the connection drops, the client reconnects and reconciles against the final `TurnResult.AssistantText`.

## Conversation management operations

All management operations (`GET /conversations`, `GET /conversations/{id}/messages`, `PATCH`, `DELETE`) are backed by `IConversationStore` and `ITranscriptStore` in Cosmos. These are the display and history reads — the Cosmos store is not the rehydration source (that is `ConversationStateEntity` in DTS).

`DELETE` with `purge: true` escalates to a GDPR hard-purge: terminates the DTS instance, deletes the entity, deletes the CLI session and workspace, deletes Cosmos documents, and deletes payload and audit blobs.

## DI registrations

| Service | Source |
|---|---|
| `DurableTaskClient` | DTS endpoint + shared `AzureCredential` |
| `IPayloadStore` | `Shared` |
| `IBlobStore` | `Shared` |
| `IWebPubSubPublisher` | Web PubSub endpoint + MI |
| `IConversationStore` | `Shared` (Cosmos) |
| `ITranscriptStore` | `Shared` (Cosmos) |
| `ISecretProvider` | `Shared` (Key Vault) |
| `IHttpClientFactory` typed clients | `Shared` (standard resilience handler) |

## Security aspects

* **No session state in the API.** The API raises events and reads Cosmos; it holds no conversation state. A compromised API instance cannot replay turns.
* **Ownership check at every per-conversation route.** The check is at the storage layer (`IConversationStore.GetAsync(ownerOid, conversationId)`), not just a field comparison in the endpoint.
* **Webhook HMAC with replay window.** The timestamp tolerance prevents a captured payload being replayed later. The `IdempotencyEntity` prevents duplicate processing of legitimately re-delivered webhooks.
* **Approval token is self-contained and signed.** An approver's click URL works without a session; the token binds `conversationId`, `approvalId`, and `approverOid` together under an HMAC.
* **RFC 7807 error responses.** No stack traces or internal details in error bodies — only a `traceId` for correlation.
* **`POST /chat` returns 202 immediately.** There is no blocking wait in the API on turn completion, so a slow model response does not hold a long-lived HTTP connection open.

## See also

* [Linking](04-linking.md) — implements the `/link/github/*` endpoints
* [Streaming](10-streaming.md) — Web PubSub negotiation and token delivery
* [Entities](05-entities.md) — `IdempotencyEntity` used for webhook deduplication
* [Security](security.md) — full threat model and network controls
