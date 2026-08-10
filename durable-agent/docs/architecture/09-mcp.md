---
title: MCP Tool Servers
description: MCP tool server principles, least-privilege enforcement, mutating tool requirements, and the reference Mcp.Graph server.
author: Microsoft
ms.date: 2026-07-17
ms.topic: concept
keywords:
  - mcp
  - tool servers
  - least privilege
  - approval gate
  - microsoft graph
estimated_reading_time: 5
---

## Purpose

MCP tool servers in `src/Mcp.*` are the external-facing capability boundaries. The Copilot CLI connects to them via the internal VNet. Each server exposes a scoped set of tools — the model can only call what the active agent profile allows.

`Mcp.Graph` is the reference implementation for Microsoft Graph (mail, calendar, files). Additional tool domains follow the same principles.

## Design rules for all MCP servers

### Least privilege

Each tool's backing identity must never exceed the user's own rights. If the tool calls Microsoft Graph, it uses a delegated token scoped to the minimum permissions the tool needs — not an application token with broad rights.

When the CLI calls a tool with a per-user token, the MCP server must forward that token to the upstream API rather than substituting a service-account credential.

### Mutating tools require an idempotency key

Every mutating tool (creates, updates, deletes) must accept an `Idempotency-Key` header (or equivalent parameter) and implement idempotent behavior. `ExecuteApprovedAction` passes the replay-stable `idempotencyKey` from the orchestrator through `IToolInvoker` as a header. If the DTS activity retries, the downstream tool sees the same key and produces the same result without re-executing the side-effect.

### Mutating tools are high-impact

Any tool that modifies external state must be flagged `Mutating = true` in its `ToolInvocation` metadata. The `onPreToolUse` hook denies it in-session; the orchestrator runs the durable approval gate before `ExecuteApprovedAction` calls `IToolInvoker`.

MCP servers do not need special code for this — the hook and orchestrator handle the flow. The server must only accept and honor the idempotency key when `ExecuteApprovedAction` calls it.

### No special instrumentation required

Tool calls are captured automatically by `CopilotTelemetryListener` from the SDK's telemetry stream. The server does not need to emit its own OTel spans for this — metadata (name, server, duration, success) is captured from the CLI events; large request/response bodies are captured by the `onPostToolUse` hook.

## Enforcement layers

Tool access is enforced at two complementary points:

```mermaid
flowchart LR
    Model -->|call tool| CLI
    CLI -->|check customAgent.tools| AllowList["Session allow-list<br/>AgentProfile.AllowedTools"]
    AllowList -->|allowed| Hook["onPreToolUse hook<br/>ToolPolicy"]
    AllowList -->|denied| DenyAllowList["deny - tool not in profile"]
    Hook -->|read-only| Execute["Tool executes<br/>via MCP server"]
    Hook -->|high-impact mutating| Deny["deny + capture<br/>durable approval gate"]
    Deny --> Wait["WaitForExternalEvent<br/>orchestrator parks"]
    Wait -->|approved| OOB["ExecuteApprovedAction<br/>via IToolInvoker"]
```

1. **Session allow-list** — `AgentProfile.AllowedTools` is set on the session at `CreateSession`. The CLI enforces this natively.
2. **`onPreToolUse` hook** — the hard runtime gate. Denies any tool not in the allow-list and any high-impact mutating tool regardless.

Neither the CLI nor the hook calls the tool for the high-impact case. The call happens out-of-session via `IToolInvoker` after approval.

## Mcp.Graph — reference implementation

`src/Mcp.Graph` exposes read-only Microsoft Graph tools by default:

* `graph.listMail` — list recent mail
* `graph.readMessage` — read a specific message
* `graph.listCalendarEvents` — list calendar events
* `graph.listFiles` — list OneDrive files

Write tools (`graph.sendMail`, `graph.createEvent`, `graph.uploadFile`) set `Mutating = true` and therefore always require durable approval before execution.

The server runs as an internal Container App (no public ingress). The CLI connects to it over the VNet.

## Security aspects

* **Least-privilege delegation.** Tools use delegated tokens, not service accounts. A tool cannot do more than the user could do in their own browser session.
* **Mutating tools never run autonomously.** The `onPreToolUse` deny + durable approval gate is a hard control — the model cannot bypass it by phrasing a request differently.
* **Idempotency key prevents double mutation on retry.** A retried `ExecuteApprovedAction` does not create a duplicate calendar event or send a second email.
* **VNet-internal only.** MCP servers are not reachable from the public internet. The CLI is the only caller.
* **No tool-response bodies in durable state.** Responses are captured by the `onPostToolUse` hook for the audit Blob. They do not flow back to the orchestrator, entity state, or Cosmos.

## See also

* [Copilot](08-copilot.md) — `ToolPolicy` and `onPreToolUse` hook
* [Activities](06-activities.md) — `IToolInvoker` and `ExecuteApprovedAction`
* [Security](security.md) — blast radius mitigation and MCP threat model
