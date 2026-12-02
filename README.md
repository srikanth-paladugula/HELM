# HELM

> Harness for Agent Execution & Lifecycle Management

[![CI configured](https://img.shields.io/badge/CI-configured-2088FF?logo=githubactions&logoColor=white)](.github/workflows/ci.yml)
[![CodeQL enabled](https://img.shields.io/badge/CodeQL-enabled-2EA44F?logo=github&logoColor=white)](.github/workflows/codeql.yml)
![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/license/mit)

HELM is a cloud-native execution platform for production AI agents, paired with
Orbit, a working full-stack reference application. It checkpoints multi-step
workflows, persists state, enforces human-in-the-loop approvals, and resumes
interrupted work across crashes, deployments, and multi-day waits, with
per-user security and distributed observability built in.

![What is HELM: two cooperating runtimes and core platform capabilities](docs/assets/helm-overview.svg)

| Layer               | Technologies and controls in this repository                                                                                |
|---------------------|-----------------------------------------------------------------------------------------------------------------------------|
| Backend and runtime | C#, .NET 10 (LTS), ASP.NET Core Minimal APIs, immutable records, async/await with `CancellationToken`                       |
| AI and orchestration | GitHub Copilot Chat SDK (headless CLI fleet), Model Context Protocol (MCP), Azure Durable Task Scheduler (DTS)              |
| Frontend client     | React 19, TypeScript, Vite, Tailwind CSS v4, Microsoft Entra ID (`@azure/msal-react`), live streaming UI                    |
| Cloud and storage   | Azure Container Apps, Cosmos DB, Blob Storage, Key Vault, Web PubSub, App Configuration, 13 modular Bicep templates         |
| Security & privacy  | Entra ID JWT auth + ownership checks, GitHub OAuth (PKCE + HMAC state), Managed Identity, SSRF egress allowlist, GDPR purge |
| Observability & CI  | OpenTelemetry, Application Insights, Grafana, GitHub Actions, CodeQL, `dotnet format`, 70% coverage gate, docs-drift gate   |

## ⚖️ Why HELM

Stateless agents work in a demo but break when work outlives a single request,
requires human sign-off, or retries after a transient failure. HELM builds
crash recovery, durable waits, idempotency, approval gates, and unified tracing
into the execution platform.

![Why HELM is needed: stateless agent failure modes compared with HELM guarantees](docs/assets/helm-why-durable.svg)

Agent frameworks optimize reasoning loops while durable workflow engines
optimize persistence. HELM unifies both layers with enterprise identity,
secret isolation, and Azure-native deployment boundaries out of the box.

![Where HELM fits in the agent and durable workflow landscape](docs/assets/helm-landscape.svg)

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

## 🏗️ Architecture

HELM uses two cooperating runtimes. GitHub Copilot owns the inner agent loop, and
Azure Durable Task Scheduler owns the outer durable plan. The model sees prompts
and tools but does not see the scheduler. The scheduler coordinates activities
and durable entities without taking over the model's tool-selection loop.

![How HELM works: four-stage architecture flow and the high-impact approval carve-out](docs/assets/helm-how-it-works.svg)

For component-level detail across APIs, durable entities, activities, Copilot
sessions, storage, and security boundaries:

![Detailed HELM durable agent architecture](docs/assets/helm-architecture.png)

Open the [interactive architecture diagram](durable-agent/docs/durable-agent-architecture.html)
to switch between the high-level, detailed, and interaction-flow views.

### Key design decisions and code map

| Design decision                                     | Problem solved                                                                                             | Key files                                                                                                                                                     |
|-----------------------------------------------------|------------------------------------------------------------------------------------------------------------|---------------------------------------------------------------------------------------------------------------------------------------------------------------|
| Deterministic versioned orchestrators (`_v1`)       | Preserves replay safety for in-flight workflows while allowing new versions to ship side-by-side           | [AgentOrchestrator_v1.cs](durable-agent/src/Worker/Orchestrators/AgentOrchestrator_v1.cs), [RunawayGuard.cs](durable-agent/src/Worker/Guards/RunawayGuard.cs) |
| Typed `ConversationStateEntity` instead of prose    | Rehydrates evicted CLI sessions reliably from structured facts while keeping entity state under 800 KB     | [ConversationStateEntity.cs](durable-agent/src/Worker/Entities/ConversationStateEntity.cs)                                                                    |
| Replay-stable idempotency and token refresh leasing | Prevents duplicate side effects on retries and serializes concurrent per-user GitHub OAuth refreshes       | [IdempotencyEntity.cs](durable-agent/src/Worker/Entities/IdempotencyEntity.cs), [TokenLeaseEntity.cs](durable-agent/src/Worker/Entities/TokenLeaseEntity.cs)  |
| Activity-local token lifetime + secret redaction    | Keeps per-user OAuth tokens out of orchestrator inputs, durable history, entity state, and telemetry       | [RunAgentTurn.cs](durable-agent/src/Worker/Activities/RunAgentTurn.cs), [SecretRedactor.cs](durable-agent/src/Worker/Copilot/SecretRedactor.cs)               |
| Hook-enforced tool policy + out-of-session approval | Denies high-impact tools in-session and runs them via `IToolInvoker` only after explicit human approval    | [ToolPolicy.cs](durable-agent/src/Worker/Copilot/ToolPolicy.cs), [ApprovalRegistryEntity.cs](durable-agent/src/Worker/Entities/ApprovalRegistryEntity.cs)     |
| `PayloadRef` blob offload over 200 KB               | Avoids hitting the 1 MB DTS message limit by uploading large payloads to Blob Storage and passing pointers | [PayloadStore.cs](durable-agent/src/Shared/Payloads/PayloadStore.cs)                                                                                          |
| Defense-in-depth API, egress, and GDPR controls     | Enforces ownership, signed webhooks with circuit breaker, outbound SSRF allowlisting, and data purge       | [OwnershipService.cs](durable-agent/src/Api/Security/OwnershipService.cs), [EgressAllowListHandler.cs](durable-agent/src/Shared/Http/EgressAllowListHandler.cs), [GdprPurgeService.cs](durable-agent/src/Api/Gdpr/GdprPurgeService.cs) |
| Modular Azure IaC and enforced CI quality gates     | Deploys all cloud resources via 13 Bicep modules and enforces format, 70% test coverage, CodeQL, and docs  | [main.bicep](durable-agent/infra/main.bicep), [ci.yml](.github/workflows/ci.yml)                                                                              |

The [architecture overview](durable-agent/docs/architecture/index.md) is the
starting point for the full documentation set and retains the Mermaid layer map.
The linked architecture pages provide focused guidance for:

* Contracts, shared infrastructure, APIs, and account linking
* Durable entities, activities, and deterministic orchestrators
* Copilot session management, MCP servers, and streaming
* Observability, infrastructure, storage, and security
* End-to-end sequence flows and key design decisions

## 🛰️ Use cases and Orbit reference agent

![What you can build with HELM: approval-gated DevOps automation and long-running research agents](docs/assets/helm-use-cases.svg)

Orbit is the reference agent built on the HELM platform in this repository. Its
backend lives in [`durable-agent/`](durable-agent/), and its React client lives in
[`agent-ui/`](agent-ui/). Together they demonstrate durable conversations,
real-time response streaming, per-user authentication, durable approval waits,
conversation history, and MCP-backed tool execution.

[![Orbit sign-in and durable workspace presented side by side](docs/assets/orbit-showcase.png)](docs/assets/orbit-showcase.png)

Use Orbit as a working example when designing a new HELM agent. Start with its
contracts and orchestrators, replace or extend the agent profile and MCP tools for
your domain, and retain the durability, security, and observability boundaries.

## 🛠️ How to build a durable agent using HELM

HELM separates the agent's inner reasoning loop from its durable outer workflow.
The model handles prompts and tool selection through GitHub Copilot, while Azure
Durable Task Scheduler owns checkpoints, retries, timers, approvals, and recovery.

Use the repository's implementation assets in this order:

1. Read the [architecture overview](durable-agent/docs/architecture/index.md) to understand the runtime invariants, project boundaries, and design decisions.
2. Follow the layer documentation from contracts and shared infrastructure through durable state, activities, and orchestrators.
3. Connect the inner agent through the Copilot session layer and expose tools through least-privilege MCP servers.
4. Add API, streaming, storage, observability, and infrastructure layers, then run the repository's build, test, coverage, and formatting gates.

Build and test the reference implementation from `durable-agent/`:

```pwsh
dotnet restore
dotnet build -c Release
dotnet test -c Release /p:CollectCoverage=true /p:Threshold=70 /p:ThresholdType=line
dotnet format --verify-no-changes --severity error
```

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

## 🔭 Upcoming features

* User-defined skills that can be associated with tasks
* Scheduled automations

## 📄 License

HELM is licensed under the MIT License.
