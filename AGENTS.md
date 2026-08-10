# AGENTS.md — Durable Agent

> Primary agent instructions (root file → read by Copilot coding agent, Copilot CLI, and VS Code agent mode).
> Non-negotiable principles live in `.specify/memory/constitution.md` — read it first; it trumps everything here.
> Behavior is documented under `durable-agent/docs/architecture/`.

## Repo layout
The .NET backend lives under `durable-agent/` (solution, `src/`, `tests/`, `infra/`, `docs/`, `observability/`). The React client lives under `agent-ui/`. Run all `dotnet`/`bicep` commands from `durable-agent/`.

## What this repo is
A **durable, multi-turn AI agent**: GitHub Copilot Chat SDK (inner agent loop) + Azure Durable Task Scheduler (outer durable plan). Per-user GitHub OAuth, Entra ID users, human-in-the-loop approvals, in-turn multi-agent. C# / **.NET 10**, Azure Container Apps, Bicep.

## Commands (use these exact ones)
```bash
cd durable-agent                        # the .NET solution root
dotnet restore
dotnet build -c Release                 # warnings are errors (Directory.Build.props)
dotnet test  -c Release \
  /p:CollectCoverage=true /p:Threshold=70 /p:ThresholdType=line   # coverage gate
dotnet format --verify-no-changes --severity error               # style gate
bicep build infra/main.bicep            # infra validates (from durable-agent/)
```
The coding agent's environment is pre-provisioned by `.github/workflows/copilot-setup-steps.yml` (.NET 10 SDK + restore).

## Project structure (where things go)
| Project | Purpose | Architecture doc |
|---|---|---|
| `durable-agent/src/Contracts` | shared records/DTOs (no deps) | `01-contracts.md` |
| `durable-agent/src/Shared` | KeyVault, PayloadStore, telemetry, options | `02-shared.md` |
| `durable-agent/src/Worker/Orchestrators` | **deterministic** orchestrators | `07-orchestrators.md` |
| `durable-agent/src/Worker/Entities` | durable entities | `05-entities.md` |
| `durable-agent/src/Worker/Activities` | all I/O (RunAgentTurn, IToolInvoker, …) | `06-activities.md` |
| `durable-agent/src/Worker/Copilot` | CLI client, hooks, sessions, compaction | `08-copilot.md` |
| `durable-agent/src/Api` | minimal API, auth, streaming | `03-api.md`, `10-streaming.md` |
| `durable-agent/src/Linking` | GitHub OAuth + token broker | `04-linking.md` |
| `durable-agent/src/Mcp.Graph` | reference MCP server | `09-mcp.md` |
| `durable-agent/infra/` | Bicep | `12-infra.md` |
| `durable-agent/tests/` | xUnit | Relevant component doc |
| `agent-ui/` | React + Vite client (Entra sign-in) | — |

## Code style
- `record` types, immutable; nullable enabled; `System.Text.Json` camelCase; file-scoped namespaces.
- Async all the way; `CancellationToken` on public async APIs.
- One example of the orchestrator shape is the canonical pattern — see `.github/instructions/orchestrators.instructions.md`.

## Git workflow
- Branch from `main`: `feat/…`, `fix/…`, `docs/…`. Conventional commit messages.
- Small, reviewable PRs scoped to one architecture component.
- Every PR fills the checklist in `.github/PULL_REQUEST_TEMPLATE.md`.

## Boundaries
- **Always:** honor `.specify/memory/constitution.md`; keep orchestrators deterministic; run build + tests before opening a PR; cite the architecture document you update.
- **Ask first:** before changing a contract in `Contracts`, an orchestrator's call sequence, `infra/**`, or `.github/**`.
- **Never:** put secrets or tool-response bodies in durable state/logs; execute a high-impact tool without the durable approval path; make an orchestrator non-deterministic; change the target framework off .NET 10.

## Specialist agents
Path-scoped rules: `.github/instructions/*.instructions.md`. Personas: `.github/agents/{test,docs,security}-agent.md`. Review shaping: `.github/skills/code-review/SKILL.md`.
