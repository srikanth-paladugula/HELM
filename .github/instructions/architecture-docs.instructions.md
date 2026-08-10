---
applyTo: "durable-agent/src/**/*.cs,durable-agent/infra/**/*.bicep"
---

# Architecture documentation sync

When modifying any source file matched by this instruction, check whether the change affects the
documentation in `docs/architecture/`. If it does, update the relevant file(s) **in the same PR**
as the code change. Do not open a separate docs PR.

## Which doc to update for which source path

| Changed path | Architecture doc |
|---|---|
| `src/Contracts/**` | [01-contracts.md](../docs/architecture/01-contracts.md) |
| `src/Shared/**` | [02-shared.md](../docs/architecture/02-shared.md) |
| `src/Api/**` | [03-api.md](../docs/architecture/03-api.md) |
| `src/Linking/**` | [04-linking.md](../docs/architecture/04-linking.md) |
| `src/Worker/Entities/**` | [05-entities.md](../docs/architecture/05-entities.md) |
| `src/Worker/Activities/**` | [06-activities.md](../docs/architecture/06-activities.md) |
| `src/Worker/Orchestrators/**` | [07-orchestrators.md](../docs/architecture/07-orchestrators.md) |
| `src/Worker/Copilot/**` | [08-copilot.md](../docs/architecture/08-copilot.md) |
| `src/Mcp.Graph/**` | [09-mcp.md](../docs/architecture/09-mcp.md) |
| `infra/**/*.bicep` | [12-infra.md](../docs/architecture/12-infra.md) |

Cross-cutting changes (correlation, telemetry, credential strategy, HTTP resilience, security controls)
also update [index.md](../docs/architecture/index.md), [11-observability.md](../docs/architecture/11-observability.md),
or [security.md](../docs/architecture/security.md) as appropriate.

If a change affects the end-to-end flow (turn sequence, approval path, resume path, compaction),
update [flows.md](../docs/architecture/flows.md) as well.

## What counts as a doc-worthy change

Update the documentation when you:

- Add, rename, or remove a public interface, class, or record type.
- Change a method's behavior, contract, or side-effects in a way a reader of the doc would be misled by the current text.
- Add or remove a component (new entity op, new activity, new endpoint, new Bicep module).
- Change a security control — threat mitigation, allowed list, approval gate condition, redaction rule.
- Change a sequence — call order in the orchestrator, steps in `RunAgentTurn`, a hook's behavior.
- Change an identifier format, key naming convention, or configuration key (update the table in `01-contracts.md` or the config reference in `12-infra.md`).

Do **not** update docs for:

- Purely internal refactors with identical external behavior (renaming a private variable, extracting a helper).
- Test-only changes with no production behavior change.
- Comment or formatting-only edits.

## How to update

1. Open the relevant doc file.
2. Find the section that describes the changed component (search by component name or method name).
3. Edit the prose, table, code snippet, or diagram to match the new behavior exactly.
4. Update Mermaid diagrams if a flow or component relationship changed.
5. Update the "See also" links if the changed component now references or is referenced by a different component.
6. Do not add new sections for things that already exist elsewhere — update in place.
7. Keep the existing YAML frontmatter; update `ms.date` to today's date.
