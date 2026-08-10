# HELM

> Harness for Agent Execution & Lifecycle Management

[![CI configured](https://img.shields.io/badge/CI-configured-2088FF?logo=githubactions&logoColor=white)](.github/workflows/ci.yml)
[![CodeQL enabled](https://img.shields.io/badge/CodeQL-enabled-2EA44F?logo=github&logoColor=white)](.github/workflows/codeql.yml)
![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/license/mit)

HELM is an execution platform for agentic AI. It checkpoints multi-step workflows,
persists state, and resumes interrupted work across failures, restarts, and long
waits, with security and observability built in.

## ✨ Features of the HELM platform

* Crash-durable orchestration with persisted history, checkpoints, retries, and replay-safe recovery
* Long-running conversations that can wait for users, approvers, schedules, or external events without holding a process open
* Human-in-the-loop approval gates for high-impact tool actions
* Idempotency controls that prevent retried activities from duplicating side effects
* Structured conversation memory and blob-backed payload handling for large agent inputs and outputs
* Live token streaming with durable progress milestones, steering, and cancellation
* Per-user Microsoft Entra ID and GitHub OAuth boundaries, with secrets stored outside durable workflow history
* Model and tool extensibility through GitHub Copilot custom agents and Model Context Protocol (MCP) servers
* End-to-end observability through OpenTelemetry, Application Insights, Grafana, and the Durable Task Scheduler dashboard
* Azure deployment through modular Bicep, plus a local emulator-based development environment

## 🛠️ How to build a durable agent using HELM

HELM separates the agent's inner reasoning loop from its durable outer workflow.
The model handles prompts and tool selection through GitHub Copilot, while Azure
Durable Task Scheduler owns checkpoints, retries, timers, approvals, and recovery.

Use the repository's implementation assets in this order:

1. Read the [durable agent specification](durable-agent/docs/durable-agent-spec.md) to understand the runtime invariants, contracts, and expected behavior.
2. Follow the [implementation plan](durable-agent/docs/durable-agent-implementation-plan.md) to build each project in dependency order, beginning with contracts and durable state.
3. Add deterministic orchestrators for control flow and activities for all I/O.
4. Connect the inner agent through the Copilot session layer and expose tools through least-privilege MCP servers.
5. Add API, streaming, storage, observability, and infrastructure layers, then validate the acceptance criteria in the specification.

Build and test the reference implementation from `durable-agent/`:

```pwsh
dotnet restore
dotnet build -c Release
dotnet test -c Release /p:CollectCoverage=true /p:Threshold=70 /p:ThresholdType=line
dotnet format --verify-no-changes --severity error
```

## 🛰️ Orbit: Durable AI Agent

Orbit is the reference agent built on the HELM platform in this repository. Its
backend lives in [`durable-agent/`](durable-agent/), and its React client lives in
[`agent-ui/`](agent-ui/). Together they demonstrate durable conversations,
real-time response streaming, per-user authentication, durable approval waits,
conversation history, and MCP-backed tool execution.

[![Orbit sign-in and durable workspace presented side by side](docs/assets/orbit-showcase.png)](docs/assets/orbit-showcase.png)

Use Orbit as a working example when designing a new HELM agent. Start with its
contracts and orchestrators, replace or extend the agent profile and MCP tools for
your domain, and retain the durability, security, and observability boundaries.

## 💻 Local setup guidance

The local environment runs the React client, Agent API, Worker, GitHub Copilot
CLI, and emulators for Durable Task Scheduler, Cosmos DB, Key Vault, and Blob
Storage. An Azure subscription is not required.

Install Docker, .NET 10, Node.js 20 or later, PowerShell 7, and the GitHub Copilot
CLI. Then run the quick-start script from the repository root:

```pwsh
./scripts/local-up.ps1
```

Open <http://localhost:4173> after the services start. Stop the environment with:

```pwsh
./scripts/local-down.ps1
```

macOS and Linux users can run `./scripts/local-up.sh` and
`./scripts/local-down.sh`. See the [local development guide](LOCAL_DEVELOPMENT.md)
for authentication setup, manual commands, service ports, verification, and
troubleshooting.

## 🏗️ Architecture

HELM uses two cooperating runtimes. GitHub Copilot owns the inner agent loop, and
Azure Durable Task Scheduler owns the outer durable plan. The model sees prompts
and tools but does not see the scheduler. The scheduler coordinates activities
and durable entities without taking over the model's tool-selection loop.

![Detailed HELM durable agent architecture](docs/assets/helm-architecture.png)

Open the [interactive architecture diagram](durable-agent/docs/durable-agent-architecture.html)
to switch between the high-level, detailed, and interaction-flow views.

The [architecture overview](durable-agent/docs/architecture/index.md) is the
starting point for the full documentation set and retains the Mermaid layer map.
The linked architecture pages provide focused guidance for:

* Contracts, shared infrastructure, APIs, and account linking
* Durable entities, activities, and deterministic orchestrators
* Copilot session management, MCP servers, and streaming
* Observability, infrastructure, storage, and security
* End-to-end sequence flows and key design decisions

## 🔭 Upcoming features

* User-defined skills that can be associated with tasks
* Scheduled automations

## 📄 License

HELM is licensed under the MIT License.
