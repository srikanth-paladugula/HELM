---
title: Streaming Subsystem
description: Web PubSub wiring, delivery guarantees, and why the streaming plane is separate from the durable plane.
author: Microsoft
ms.date: 2026-07-17
ms.topic: concept
keywords:
  - streaming
  - web pubsub
  - token stream
  - message delta
estimated_reading_time: 5
---

## Purpose

The streaming subsystem delivers token-by-token model output to connected clients in near-real time. It runs on a separate, non-durable plane — intentionally separate from DTS `customStatus`.

## Why two delivery planes

DTS `customStatus` is replayed during crash recovery. If token-stream events were stored there, recovery would re-emit every token from every prior turn to all connected clients — a thundering flood of stale events.

The design uses two planes with different contracts:

| Plane | Purpose | Durability | Delivery |
|---|---|---|---|
| DTS `customStatus` | Milestones: "turn started", "awaiting approval", "complete" | Durable — replayed on recovery | At-most-once to observers |
| Web PubSub | Token stream, tool events, compaction progress | Non-durable — ephemeral | Best-effort, scoped to group |

## Web PubSub wiring

```mermaid
sequenceDiagram
    participant Client
    participant API
    participant WPS as Web PubSub
    participant RAT as RunAgentTurn activity
    participant CLI as Copilot CLI

    Client->>API: GET /conversations/{id}/negotiate
    API->>API: Verify ownership
    API-->>Client: { url, accessToken } scoped to group conv:{id}
    Client->>WPS: Connect to group conv:{id}

    RAT->>CLI: session.SendAndWaitAsync(prompt)
    loop model generating
        CLI-->>RAT: assistant.message_delta
        RAT->>WPS: PublishToGroup("conv:{id}", delta)
        WPS-->>Client: message_delta event
    end
    CLI-->>RAT: session.idle (turn complete)
    RAT-->>Orch: TurnResult
```

`RunAgentTurn` subscribes to the SDK's streaming events as part of step 7 and forwards them to `IWebPubSubPublisher.PublishToGroup("conv:{conversationId}", ...)`.

**Events forwarded:**

| SDK event | Meaning |
|---|---|
| `assistant.message_delta` | One token chunk — the main streaming payload |
| `assistant.intent` | Status line (e.g. "Searching calendar...") |
| `assistant.reasoning_delta` | Reasoning tokens, if surfacing reasoning |
| `tool.execution_start` / `tool.execution_progress` / `tool.execution_complete` | Tool activity indicators |
| `subagent.selected` / `subagent.started` / `subagent.completed` | In-turn agent delegation events |

## Negotiation

`GET /conversations/{id}/negotiate` verifies ownership (same auth check as `/chat`), then returns a Web PubSub client access URL scoped to the group `conv:{conversationId}`. The access token grants the client read access to that group only — not to other conversations.

## Delivery guarantees

The stream is **best-effort**. Web PubSub does not guarantee delivery if the client is disconnected.

The durable record — `TurnResult.AssistantText` in the orchestrator output — is the authoritative final answer. On reconnect, the client fetches `GET /conversations/{id}` and reconciles against the partial stream it received. If the turn already completed, the full answer is available from `GET /conversations/{id}/messages`.

Clients must not treat the stream as authoritative. The stream is a latency optimization; correctness falls back to the Cosmos transcript.

## Security aspects

* **Per-conversation access URL.** The Web PubSub client token is scoped to `conv:{conversationId}`. A client with a token for conversation A cannot read the stream for conversation B.
* **Ownership check before negotiation.** The negotiate endpoint verifies Entra JWT and conversation ownership before issuing the access token — the same checks as `/chat`.
* **Non-durable stream contains no secrets.** `SecretRedactor` in `onPostToolUse` runs before tool results reach the stream. The activity only forwards `assistant.message_delta` and status events — not raw tool responses.
* **Stream is not a channel for tool results.** Tool execution events (`tool.execution_*`) carry status indicators only, not the full tool response body.

## See also

* [API layer](03-api.md) — `/negotiate` endpoint
* [Activities](06-activities.md) — `RunAgentTurn` step 7 wires the stream
* [Observability](11-observability.md) — tool results go to the audit Blob, not the stream
