---
title: Observability
description: Unified distributed tracing, metrics, tool-response audit, DTS dashboard integration, and Grafana dashboards.
author: Microsoft
ms.date: 2026-07-17
ms.topic: concept
keywords:
  - observability
  - opentelemetry
  - app insights
  - grafana
  - distributed tracing
  - audit
estimated_reading_time: 10
---

## Purpose

Observability in this system has three goals:

1. **Root-cause any turn** — from the HTTP request through the orchestration, activity, Copilot model call, and each tool invocation — as one unified trace.
2. **Audit every tool call** — what the model called, with what arguments, what it returned, and whether a secret was redacted.
3. **Surface context rot** — detect when compaction frequency is increasing or the "after-tokens" count is trending up, indicating context quality is degrading.

## Architecture

```mermaid
flowchart TD
    API["Api<br/>requests + middleware spans"]
    Worker["Worker<br/>activity + orchestration spans"]
    SDK["Copilot SDK<br/>model + tool spans"]
    DTSSrc["DTS SDK<br/>Microsoft.DurableTask"]
    Distro["Azure Monitor<br/>OpenTelemetry Distro<br/>UseAzureMonitor"]
    AppIns["Application Insights<br/>workspace-based"]
    Grafana["Azure Managed Grafana<br/>Azure Monitor data source"]
    AuditBlob["Audit Blob container<br/>tool request/response bodies"]

    API --> Distro
    Worker --> Distro
    SDK --> Distro
    DTSSrc --> Distro
    Distro --> AppIns
    AppIns --> LogAnalytics["Log Analytics workspace"]
    LogAnalytics --> Grafana
    LogAnalytics --> Alerts["Azure Monitor alerts"]
    Distro --> AuditBlob
```

One `TracerProvider` registers both `Microsoft.DurableTask` and the Copilot SDK `ActivitySource`. All spans export to the same Application Insights workspace. This is what makes the full trace visible in one query.

## Three lenses

### 1. Inner-loop telemetry (SDK TelemetryConfig)

`CopilotTelemetryListener` (in `Worker/Copilot`) subscribes to SDK events and builds:

* **`ToolInvocation`** per tool call — name, MCP server, mutating flag, idempotency key, duration, success, `AuditBlobUri`.
* **`TurnTelemetry`** per turn — token counts, `apiEndpoint`, `CompactionEvent` (if compaction fired), full `ToolInvocation` list.
* **Compaction events** — `BeforeTokens`, `AfterTokens`, checkpoint ID.

These are emitted to App Insights as custom events. **They never enter entity state, DTS inputs, or model context.** Tool bodies go to the audit Blob via `onPostToolUse`; only metadata flows to App Insights.

### 2. App Insights rollup

`TurnTelemetry` custom events join Copilot SDK spans to the durable plan via the correlation tags:

* `conversationId` — every span for a conversation
* `instanceId` — the DTS orchestration instance
* `turnId` — a specific turn
* `sessionId` — the Copilot CLI session
* `oid` — the user (non-PII stable identifier)

`CorrelationMiddleware` (API) and the worker `ITelemetryInitializer` stamp these tags on every span before it exports. No span reaches App Insights without them where applicable.

### 3. DTS dashboard

The DTS dashboard is an orchestration-instance viewer, not an OTel span explorer. It shows:

* Instance list with status
* Full replay history (activity inputs/outputs, entity calls, external events)
* Pending external events (open approvals visible)
* `customStatus` — per-turn milestone metadata

`customStatus` is written by the orchestrator to include `traceId` + a compact `ToolSummary` (tool names, counts, durations — metadata only). An operator clicks the `traceId` to open the full span tree in App Insights or Grafana.

## Unified distributed trace

```
create_orchestration (from API)
└─ orchestration: AgentOrchestrator_v1
   ├─ activity: RunAgentTurn
   │  └─ copilot.sendAndWait
   │     ├─ tool: graph.listIncidents
   │     └─ tool: graph.draftMessage
   ├─ activity: PersistTranscript
   ├─ activity: NotifyApprover          [if approval needed]
   └─ (timer) approval wait
```

This trace exists in App Insights because:

1. DTS SDK auto-emits parent spans per orchestration and child spans per activity, propagating W3C trace context.
2. `RunAgentTurn` runs inside the DTS activity span. The ambient `Activity.Current` carries the `traceparent` into the Copilot SDK.
3. The Copilot SDK emits model + tool spans as children of that activity span.
4. All sources share one `TracerProvider` and one App Insights workspace.

**No spans are created in the orchestrator.** Replay would duplicate them. All Copilot/tool spans originate inside activities, which the DTS SDK already scopes to a non-replayed activity span.

## Tool-response audit

Every inner-loop tool response is a compliance record:

1. `onPostToolUse` hook runs `SecretRedactor` on the result.
2. If `Telemetry__CaptureToolBodies = true`, the hook writes the raw (pre-redaction) request + response to `audit/` Blob (sha256-addressed, MI-only access).
3. The `AuditBlobUri` is stored in the `ToolInvocation` record and emitted to App Insights.
4. App Insights holds the metadata (name, server, timing, success, blob URI). The Blob holds the body.

The audit Blob has its own lifecycle tier, independent of conversation TTL. Compliance retention can outlive the conversation.

Tool bodies are **never** written to entity state, `customStatus`, Cosmos, or the rehydration digest.

## Grafana dashboards

Azure Managed Grafana queries Application Insights via the Azure Monitor data source. The dashboards in `observability/grafana-dashboard-conversation.json`:

**Trace panel (Azure Traces):** queries by `operation_Id` (the trace ID). Returns the end-to-end transaction with Copilot tool spans nested under `activity:RunAgentTurn`.

**Turn metrics (KQL):**

| Metric | Signal |
|---|---|
| Prompt / completion tokens | Cost and usage per turn |
| Tool call rate | How many tools per turn |
| Tool latency p95 | Performance |
| `CompactionEvent` frequency | Context rot indicator |
| `AfterTokens` trend | Context rot indicator — rising means compaction is less effective |
| Approval pending age | SLA compliance |
| Orchestration failure rate | System health |

**Logs panel (KQL over `traces`):** filtered by `customDimensions.conversationId`. All secrets pre-redacted by the time logs leave the worker.

**Conversation drilldown:** variable-driven dashboard keyed by `conversationId`. Shows trace, tokens, tools, compaction, logs, and a data link to the DTS dashboard for control actions (pause/resume/terminate). Grafana is read-only observability — control-plane actions stay in DTS.

## Alerts

Azure Monitor alerts configured via `monitor.bicep`:

| Alert | What it fires on |
|---|---|
| Failed orchestrations | Any orchestration that terminates with a failure |
| Activity retry exhaustion | An activity hits max retries |
| Pending approvals > SLA | An approval waits longer than `Approval__DefaultSla` |
| CLI replica unhealthy | `client.getStatus()` failures |
| Token refresh failure rate | GitHub token refresh errors trending up |
| `ReLinkRequired` count | Users whose GitHub account needs re-linking |
| `CompactionEvent` frequency | Compaction firing more often than baseline |
| `AfterTokens` trend | Context quality degrading post-compaction |

## Security aspects

* **Secrets are redacted before telemetry leaves the activity.** `SecretRedactor` runs in `onPostToolUse` before the result enters the audit Blob or App Insights.
* **Audit Blob is MI-only.** No public access. Only the worker's UAMI has `Storage Blob Data Contributor` on the `audit` container.
* **Correlation tags are non-PII.** `oid` is an Entra object ID — a stable, opaque user identifier. Email addresses and display names are not in telemetry.
* **`customStatus` carries metadata only.** `traceId` + tool name/count/duration. No tool response bodies, no assistant text, no secrets.
* **Grafana is read-only.** No write-back to DTS or Cosmos from Grafana. Control-plane actions require going to the DTS dashboard.

## See also

* [Activities](06-activities.md) — `EmitTelemetry` and `CopilotTelemetryListener`
* [Copilot](08-copilot.md) — `CopilotTelemetryMapper` builds `ToolInvocation` records
* [Shared](02-shared.md) — OTel bootstrap in `Shared`
* [Infrastructure](12-infra.md) — `monitor.bicep` and `grafana.bicep`
