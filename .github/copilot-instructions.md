# Copilot repository instructions — Durable Agent

Repo-wide guidance for GitHub Copilot (chat, coding agent, **and Copilot code review**). The full agent guide is `AGENTS.md`; non-negotiables are in `.specify/memory/constitution.md`; behavior is specified in `durable-agent/docs/durable-agent-spec.md`. Keep this file concise and task-agnostic. The .NET backend lives under `durable-agent/`; the React client under `agent-ui/`.

## Project
Durable, multi-turn AI agent on the **GitHub Copilot Chat SDK** (inner loop) + **Azure Durable Task Scheduler** (outer plan). C# / **.NET 10**, Azure Container Apps, Bicep. Per-user GitHub OAuth; Entra ID users; human-in-the-loop approvals.

## How to build, test, validate
- All commands run from `durable-agent/` (the .NET solution root).
- Build: `dotnet build -c Release` (warnings are errors).
- Test + coverage gate: `dotnet test -c Release /p:CollectCoverage=true /p:Threshold=70 /p:ThresholdType=line`.
- Style: `dotnet format --verify-no-changes --severity error`.
- Tests derive from the acceptance criteria in spec §21.

## Architecture rules Copilot must respect (and flag in review)
- **Determinism:** orchestrator code (anything under `**/Orchestrators/**`) must not use `DateTime.UtcNow`, `Guid.NewGuid()`, I/O, `Task.Delay`, or config reads — use `ctx.*`. Flag any violation. (§8.2)
- **Invariant:** the model never knows DTS exists; DTS never executes a tool call **via the Copilot session**. The sole exception is `ExecuteApprovedAction` (§8.4/§10.3/C0): a high-impact tool is **denied in the session** and re-executed out-of-session via `IToolInvoker` **after explicit human approval** — this deliberate carve-out preserves the invariant's intent by keeping DTS off the model's hot path. Flag any tool execution that bypasses this path. (§1)
- **Secrets/tokens:** the per-user GitHub token lives only in activity-local memory — never in inputs, `customStatus`, entity state, telemetry, or logs. Flag any leak. (§16)
- **Tool responses are audit-only** — never written to `ConversationStateEntity` or re-injected into context. (§15.4)
- **Mutations are idempotent**, gated by a replay-stable key. (§9.3)
- **PayloadRef** for anything >200 KB crossing a DTS boundary. (§4.1)

## Code review focus (for Copilot code review)
Prioritize: determinism violations in orchestrators; secret/token leakage; missing idempotency on mutating activities; tool bodies entering durable state; missing/!updated tests for changed behavior; un-updated docs on behavior change; framework drift off .NET 10. See `.github/skills/code-review/SKILL.md` for the full checklist.

## Conventions
`record` types; nullable enabled; file-scoped namespaces; `System.Text.Json` camelCase; async with `CancellationToken`. Small PRs scoped to one spec component.
