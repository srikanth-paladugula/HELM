# AGENTS.md — Durable Agent

> Primary agent instructions (root file → read by Copilot coding agent, Copilot CLI, and VS Code agent mode).
> Non-negotiable principles live in `.specify/memory/constitution.md` — read it first; it trumps everything here.
> Behavior source of truth: `durable-agent/docs/durable-agent-spec.md`. Build playbook: `durable-agent/docs/durable-agent-implementation-plan.md`.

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
| Project | Purpose | Key spec |
|---|---|---|
| `durable-agent/src/Contracts` | shared records/DTOs (no deps) | §4 |
| `durable-agent/src/Shared` | KeyVault, PayloadStore, telemetry, options | §14, §15.1 |
| `durable-agent/src/Worker/Orchestrators` | **deterministic** orchestrators | §8 |
| `durable-agent/src/Worker/Entities` | durable entities | §9 |
| `durable-agent/src/Worker/Activities` | all I/O (RunAgentTurn, IToolInvoker, …) | §10 |
| `durable-agent/src/Worker/Copilot` | CLI client, hooks, sessions, compaction | §11 |
| `durable-agent/src/Api` | minimal API, auth, streaming | §5, §6, §13 |
| `durable-agent/src/Linking` | GitHub OAuth + token broker | §7 |
| `durable-agent/src/Mcp.Graph` | reference MCP server | §12 |
| `durable-agent/infra/` | Bicep | §18, §19 |
| `durable-agent/tests/` | xUnit (criteria in §21) | §21 |
| `agent-ui/` | React + Vite client (Entra sign-in) | — |

## Code style
- `record` types, immutable; nullable enabled; `System.Text.Json` camelCase; file-scoped namespaces.
- Async all the way; `CancellationToken` on public async APIs.
- One example of the orchestrator shape is the canonical pattern — see `.github/instructions/orchestrators.instructions.md`.

## Git workflow
- Branch from `main`: `feat/…`, `fix/…`, `docs/…`. Conventional commit messages.
- Small, reviewable PRs scoped to one spec component (follow the implementation-plan phases).
- Every PR fills the checklist in `.github/PULL_REQUEST_TEMPLATE.md`.

## Boundaries
- **Always:** honor `.specify/memory/constitution.md`; keep orchestrators deterministic; run build + tests before opening a PR; cite the spec section you implement.
- **Ask first:** before changing a contract in `Contracts`, an orchestrator's call sequence, `infra/**`, or `.github/**`.
- **Never:** put secrets or tool-response bodies in durable state/logs; execute a high-impact tool without the durable approval path; make an orchestrator non-deterministic; change the target framework off .NET 10.

## Specialist agents
Path-scoped rules: `.github/instructions/*.instructions.md`. Personas: `.github/agents/{test,docs,security}-agent.md`. Review shaping: `.github/skills/code-review/SKILL.md`.
