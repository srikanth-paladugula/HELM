# Contributing

## Flow
1. Read `.specify/memory/constitution.md` (non-negotiables) and the relevant `durable-agent/docs/durable-agent-spec.md` section.
2. Branch from `main` (`feat/…`, `fix/…`, `docs/…`). Keep PRs scoped to one spec component (follow `durable-agent/docs/durable-agent-implementation-plan.md` phases).
3. Build + test locally (from `durable-agent/`):
   - `dotnet build -c Release` · `dotnet test -c Release /p:CollectCoverage=true /p:Threshold=70 /p:ThresholdType=line` · `dotnet format --verify-no-changes`
4. Fill the PR checklist. CI (build, coverage, format, docs-drift, CodeQL) must be green; CODEOWNERS review required.

## Working with Copilot agents
- The coding agent uses `AGENTS.md`, `.github/copilot-instructions.md`, `.github/instructions/**`, and `.github/agents/**`.
- Delegate scoped tasks (one phase/component). Review the agent's PR against the constitution checklist like any human PR.
