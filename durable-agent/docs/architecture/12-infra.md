---
title: Infrastructure and Deployment
description: Bicep modules, Container Apps topology, scale rules, Managed Identity role assignments, and environment configuration.
author: Microsoft
ms.date: 2026-07-17
ms.topic: concept
keywords:
  - bicep
  - infrastructure
  - container apps
  - managed identity
  - role assignments
estimated_reading_time: 8
---

## Purpose

`infra/` contains Bicep modules that provision every Azure resource the system needs. `main.bicep` composes the modules and exposes outputs (endpoints, Managed Identity principal IDs).

There are no connection strings or embedded credentials anywhere. Every service-to-service connection uses the User-Assigned Managed Identities (UAMIs) provisioned by `identity.bicep`.

## Module map

```mermaid
graph TD
    main["main.bicep"] --> network
    main --> identity
    main --> dts
    main --> keyvault
    main --> appconfig
    main --> storage
    main --> cosmos
    main --> webpubsub
    main --> containerapps
    main --> observability
    main --> monitor
    main --> grafana

    identity -->|UAMI principal IDs| keyvault
    identity -->|UAMI principal IDs| dts
    identity -->|UAMI principal IDs| cosmos
    identity -->|UAMI principal IDs| storage
    identity -->|UAMI principal IDs| appconfig
    identity -->|UAMI principal IDs| webpubsub
```

## Modules

### network.bicep

* VNet with subnets for the Container Apps environment, Private Endpoints, and egress.
* Private DNS zones for every Azure service with a Private Endpoint.
* Private Endpoints: DTS, Key Vault, Blob Storage, Cosmos DB, App Configuration, Web PubSub, App Insights ingestion.

No Azure service is reachable from the public internet except `agent-api` (via Front Door + WAF → APIM → Container App). All worker-to-service traffic stays within the VNet.

### identity.bicep

* User-Assigned Managed Identity `agent-api` — attached to the API Container App.
* User-Assigned Managed Identity `agent-worker` — attached to the Worker and CLI Container Apps.
* All RBAC role assignments for both UAMIs, listed below.

Role assignments by UAMI:

| UAMI | Resource | Role |
|---|---|---|
| `agent-api` | DTS scheduler | `Durable Task Data Contributor` |
| `agent-api` | Key Vault | `Key Vault Secrets User` |
| `agent-api` | Web PubSub | `Web PubSub Service Owner` |
| `agent-api` | Blob Storage | `Storage Blob Data Contributor` |
| `agent-api` | Cosmos DB | `Cosmos DB Built-in Data Contributor` |
| `agent-api` | App Configuration | `App Configuration Data Reader` |
| `agent-worker` | DTS scheduler | `Durable Task Data Contributor` |
| `agent-worker` | Key Vault | `Key Vault Secrets User` |
| `agent-worker` | Blob Storage | `Storage Blob Data Contributor` |
| `agent-worker` | Cosmos DB | `Cosmos DB Built-in Data Contributor` |
| `agent-worker` | App Configuration | `App Configuration Data Reader` |
| Operators (SRE) | DTS scheduler | `Durable Task Data Reader` |

### dts.bicep

* `Microsoft.DurableTask/schedulers` — Dedicated SKU.
* Task hubs for `dev`, `test`, `prod`.
* Autopurge policy (terminates completed instances after retention window).

### keyvault.bicep

* Key Vault with RBAC authorization model (not access policies).
* Soft-delete and purge protection enabled.
* Private Endpoint.
* `Key Vault Secrets User` role assigned to both UAMIs.

### appconfig.bicep

* Azure App Configuration store.
* Per-environment labels (`dev`, `test`, `prod`) — the host picks its label from `ASPNETCORE_ENVIRONMENT`.
* `App Configuration Data Reader` role assigned to both UAMIs.
* Sentinel key for `IOptionsMonitor<T>` hot reload.

No secrets in App Configuration. Secrets live in Key Vault only.

### storage.bicep

* Storage account with Blob containers:
  * `payloads` — DTS boundary envelope blobs (sha256-addressed, tied to conversation TTL)
  * `audit` — tool request/response bodies (compliance retention)
  * `artifacts` — business artifacts produced by turns
* Azure Files share for Copilot CLI session state (`/root/.copilot/session-state`)
* Premium tier for Azure Files (IOPS-sensitive)
* Private Endpoint

### cosmos.bicep

* Cosmos DB (NoSQL API) account.
* `agent` database.
* `conversations` container — PK `/ownerOid`, autoscale, `ConversationSummary` documents.
* `messages` container — PK `/conversationId`, autoscale, `MessageRecord` documents with TTL (`Cosmos__TranscriptTtlDays`).
* Managed Identity data-plane RBAC: `Cosmos DB Built-in Data Contributor` for both UAMIs.
* Private Endpoint.

### webpubsub.bicep

* Web PubSub hub `agentstream`.
* `Web PubSub Service Owner` role for `agent-api` UAMI.

### containerapps.bicep

Container Apps environment (VNet-integrated) and apps:

| App | Ingress | Min replicas | Notes |
|---|---|---|---|
| `agent-api` | External (HTTPS) | 1 | Entra auth middleware; Managed Identity `agent-api` |
| `agent-worker` | Internal | 1 | KEDA scaler on DTS work-item depth; Managed Identity `agent-worker` |
| `copilot-cli` | Internal | **2** | Azure Files mount; KEDA on CPU/concurrent sessions; Managed Identity `agent-worker` |
| `mcp-graph` | Internal | 1 | Managed Identity `agent-worker` |

Scale rules:

* `agent-api` — HTTP concurrency.
* `agent-worker` — KEDA on DTS work-item queue depth.
* `copilot-cli` — min 2 replicas (high availability requirement); CPU and concurrent session count.

The Copilot CLI image is built from GitHub releases (pin `COPILOT_VERSION`). No official image exists; the Dockerfile is maintained in the repo.

### monitor.bicep + observability.bicep

* Log Analytics workspace (workspace-based).
* Application Insights connected to the workspace.
* Azure Monitor alert rules for the signals listed in [Observability](11-observability.md).

### grafana.bicep

* Azure Managed Grafana instance.
* Azure Monitor data source with MSI authentication pointing at the Log Analytics workspace.
* Provisioned dashboards from `observability/grafana-dashboard-conversation.json`.

## Container Apps environment topology

```mermaid
graph TD
    subgraph Public ["Public internet"]
        FD[Front Door + WAF]
        APIM[API Management]
    end

    subgraph VNet ["VNet — Container Apps environment"]
        API["agent-api<br/>external ingress"]
        Worker["agent-worker<br/>internal"]
        CLI["copilot-cli x2<br/>internal, Azure Files"]
        MCP["mcp-graph<br/>internal"]

        API -->|DTS gRPC| DTS_PE["DTS Private Endpoint"]
        API -->|Cosmos| COS_PE["Cosmos Private Endpoint"]
        API -->|WebPubSub| WPS_PE["Web PubSub Private Endpoint"]
        Worker -->|DTS gRPC| DTS_PE
        Worker -->|JSON-RPC| CLI
        CLI --> MCP
        Worker -->|Key Vault| KV_PE["Key Vault Private Endpoint"]
        Worker -->|Blob| Blob_PE["Blob Private Endpoint"]
        Worker -->|Cosmos| COS_PE
    end

    FD --> APIM --> API
```

## Configuration bootstrap

The only environment variable required at startup is `AppConfig__Endpoint` (plus `ASPNETCORE_ENVIRONMENT`). The App Configuration provider loads every other setting from the store on startup, keyed by the environment label.

Container Apps env vars serve as overrides for local-dev convenience. In production, the authoritative source is App Configuration.

## Security aspects

* **No public ingress to workers or internal services.** Only `agent-api` has an external HTTP ingress. Everything else is VNet-internal.
* **Private Endpoints for all Azure services.** DTS, Key Vault, Blob, Cosmos, App Configuration, Web PubSub, and App Insights ingestion are all accessed via Private Endpoints — no traffic to public Azure endpoints.
* **RBAC-only Key Vault.** Access policies are not used. Every Key Vault access is an RBAC role assignment to a specific UAMI.
* **Least-privilege role assignments.** Each UAMI has exactly the roles it needs. SRE operators get read-only DTS access by default.
* **Azure Files for CLI session state.** Session state never leaves the Azure environment. The file share is on a storage account that is Private Endpoint-only.
* **`agent-api` identity is separate from `agent-worker` identity.** A compromise of the API does not grant access to the Worker's secrets or DTS data-plane operations beyond what `agent-api` needs.

## See also

* [Shared](02-shared.md) — credential strategy that all modules target
* [Observability](11-observability.md) — what `monitor.bicep` and `grafana.bicep` produce
* [Security](security.md) — full threat model with network and identity controls
