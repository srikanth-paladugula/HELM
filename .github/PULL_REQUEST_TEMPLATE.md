## What & why
<!-- Link the spec section(s): e.g. implements §10.1 RunAgentTurn -->
Spec ref: §

## Constitution checklist (non-negotiables — see `.specify/memory/constitution.md`)
- [ ] Orchestrators stay **deterministic** (no `UtcNow`/`Guid.NewGuid()`/I/O; use `ctx.*`) — §8.2
- [ ] The model never knows DTS exists; DTS never sees a tool call — §1 invariant
- [ ] Per-user GitHub token only in activity-local memory; never in inputs/status/entity/logs — §16
- [ ] Mutating actions are **idempotent** (replay-stable key) — §9.3
- [ ] Tool responses are audit-only (App Insights), never in the entity / re-injected — §15.4

## Quality gates
- [ ] Tests added/updated; coverage maintained (CI threshold ≥70% line)
- [ ] `docs/durable-agent-spec.md` (or relevant docs) updated for any behavior change
- [ ] Security: no new secrets in code; least-privilege preserved; CodeQL clean
- [ ] `dotnet format` clean; build has no warnings
