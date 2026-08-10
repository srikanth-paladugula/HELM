---
title: GitHub Linking and Token Lifecycle
description: GitHub OAuth web-flow, per-user token storage in Key Vault, refresh serialization via TokenLeaseEntity, and the approval token format.
author: Microsoft
ms.date: 2026-07-17
ms.topic: concept
keywords:
  - github oauth
  - token lifecycle
  - key vault
  - pkce
  - token lease
estimated_reading_time: 6
---

## Purpose

`src/Linking` owns the GitHub OAuth web-flow that links a user's Entra identity to their GitHub account, and the token lifecycle — storage, expiry checking, serialized refresh, and the escape hatch when re-linking is required.

GitHub tokens are the only credentials in the system that are per-user and not Managed Identity. They require special handling.

## Token storage layout

Each linked user has three secrets in Key Vault:

| Secret name | Content |
|---|---|
| `gh-token-{oid}` | GitHub OAuth access token |
| `gh-refresh-{oid}` | GitHub refresh token |
| `gh-exp-{oid}` | Expiry timestamp of the access token |

All names are built via `SecretNames.GhToken(oid)` etc. — never string literals.

## Linking flow

```mermaid
sequenceDiagram
    participant User
    participant API
    participant GitHub
    participant KeyVault

    User->>API: POST /link/github/start
    API->>API: Generate HMAC-signed state + PKCE code_verifier
    API-->>User: authorizeUrl + state
    User->>GitHub: Follow authorizeUrl (consent screen)
    GitHub->>API: GET /link/github/callback code + state
    API->>API: Verify state signature + expiry recover oid + verifier
    API->>GitHub: Exchange code + verifier for access_token
    GitHub-->>API: access_token + refresh_token + expires_in
    API->>KeyVault: Write gh-token-oid, gh-refresh-oid, gh-exp-oid
    API-->>User: 302 to app linked page
```

PKCE (`S256`) is used to bind the code exchange to the same request that started the flow. The `state` is HMAC-signed to prevent CSRF — an unsigned or expired `state` is rejected before the code exchange.

## Token retrieval and refresh

`ITokenBroker.GetUsableTokenAsync(oid)` is called by `RunAgentTurn` each time a Copilot session needs a token. The call sequence:

```mermaid
flowchart TD
    A["Read gh-exp-{oid}"] --> B{"> now + 2m?"}
    B -->|Yes| C["Return gh-token-{oid}"]
    B -->|No| D["Acquire TokenLeaseEntity[oid]"]
    D --> E{Double-check expiry}
    E -->|Still expired| F["POST GitHub /refresh<br/>with gh-refresh-{oid}"]
    F --> G{Success?}
    G -->|Yes| H["Write new secrets<br/>Release lease<br/>Return token"]
    G -->|No - invalid_grant| I["Release lease<br/>Throw ReLinkRequiredException"]
    E -->|Now valid - concurrent refresh won| J["Release lease<br/>Return token"]
```

The `TokenLeaseEntity` serializes concurrent refresh attempts for the same `oid`. Without it, two concurrent turns for the same user with an expiring token would both attempt to refresh — the second refresh would fail because the refresh token is single-use after the first succeeds.

The 2-minute buffer before expiry ensures the token is still valid when the Copilot session uses it, even with minor clock skew.

`ReLinkRequiredException` propagates to `RunAgentTurn` as a terminal result: the turn ends with a message asking the user to re-link their GitHub account via `POST /link/github/start`.

## Approval token format

When `NotifyApprover` sends a Teams card or email, the action URL embeds a signed approval token:

```
base64url(payload) + "." + base64url(HMAC-SHA256(payload, signingKey))
```

Where `payload` is:

```json
{ "conversationId": "conv-...", "approvalId": "appr-...", "approverOid": "...", "exp": "..." }
```

The signing key is read from Key Vault via `ISecretProvider`. The `ApprovalController` decodes and verifies this token before calling `RaiseEventAsync`. The approver does not need an Entra session to click Approve — the token is self-contained and bound to a specific `approverOid`.

## Security aspects

* **Raw GitHub tokens never cross DTS boundaries.** Only `oid` is passed as the activity input; `RunAgentTurn` fetches the token inside the activity via `ITokenBroker`. The token lives in activity-local memory for the duration of the turn and then is released.
* **PKCE prevents authorization code interception.** Even if the callback URL is captured by a third party, the code cannot be exchanged without the `code_verifier`.
* **HMAC-signed `state` prevents CSRF.** The state is short-lived (10 min) and includes a nonce.
* **Lease prevents refresh token exhaustion.** Serialized refresh avoids issuing multiple refresh attempts simultaneously, any one of which would invalidate the token for the others.
* **Token never in logs or `customStatus`.** The telemetry initializer in `Shared` ensures no value tagged as a secret reaches any log sink. The `ITokenBroker` contract forbids logging the token at any point.
* **Approval token bound to approver OID.** A captured approval URL cannot be used by a different identity — the `approverOid` in the token must match the caller's Entra `oid`.

## See also

* [Activities](06-activities.md) — `RunAgentTurn` step 2 calls `ITokenBroker`
* [Entities](05-entities.md) — `TokenLeaseEntity` serializes refresh
* [Shared](02-shared.md) — `ISecretProvider` backs token storage
* [Security](security.md) — token leakage threat and mitigations
