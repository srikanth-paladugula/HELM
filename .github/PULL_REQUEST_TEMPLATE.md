## What & why
<!-- Link the relevant architecture document or constitution principle. -->
Architecture/doc ref:

## Constitution checklist (non-negotiables — see `.specify/memory/constitution.md`)
- [ ] Orchestrators stay **deterministic** (no `UtcNow`/`Guid.NewGuid()`/I/O; use `ctx.*`)
- [ ] The model never knows DTS exists; DTS never sees a tool call
- [ ] Per-user GitHub token only in activity-local memory; never in inputs/status/entity/logs
- [ ] Mutating actions are **idempotent** (replay-stable key)
- [ ] Tool responses are audit-only (App Insights), never in the entity / re-injected

## Quality gates
- [ ] Tests added/updated; coverage maintained (CI threshold ≥70% line)
- [ ] Relevant architecture docs updated for any behavior change
- [ ] Security: no new secrets in code; least-privilege preserved; CodeQL clean
- [ ] `dotnet format` clean; build has no warnings
