# Code review skill — Durable Agent

Shape Copilot code review around this repo's invariants. Review every PR against, in priority order:

1. **Orchestrator determinism** (`**/Orchestrators/**`): flag `DateTime.UtcNow`, `Guid.NewGuid()`, I/O, `Task.Delay`, env/config reads.
2. **Token/secret leakage**: the per-user GitHub token or any secret appearing in inputs, `customStatus`, entity state, telemetry, or logs.
3. **Idempotency**: mutating activities without a replay-stable key, or not passing it downstream.
4. **Tool responses in durable state**: tool request/response bodies written to `ConversationStateEntity` or re-injected into context (must be audit-only).
5. **Approval bypass**: high-impact/mutating tool executed in-session instead of denied→durable-approval→`IToolInvoker`.
6. **Versioning**: changes to a deployed orchestrator's call sequence (must ship `_v2`).
7. **PayloadRef**: >200 KB values crossing a DTS boundary as raw strings.
8. **Tests**: behavior change without corresponding tests.
9. **Docs drift**: behavior change without an architecture docs update.
10. **Framework**: any drift off **.NET 10**, or new warnings.

Be specific and cite the constitution principle or architecture document. Prefer actionable suggestions the author can apply in one click.
