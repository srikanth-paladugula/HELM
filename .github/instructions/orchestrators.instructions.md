---
applyTo: "durable-agent/src/Worker/Orchestrators/**/*.cs"
---
# Orchestrator rules (determinism-critical — spec §8.2, §21.2)
Orchestrators are **replayed**. They MUST be deterministic.
- NEVER use `DateTime.UtcNow` → use `ctx.CurrentUtcDateTime`.
- NEVER use `Guid.NewGuid()` → use `ctx.NewGuid()`.
- NEVER do network/disk I/O, `Task.Delay`, env/config reads, or call non-deterministic libraries. Put all of that in **activities** or **entities**.
- Wait via `ctx.WaitForExternalEvent`/`ctx.CreateTimer`; call work via `ctx.CallActivityAsync`/`ctx.Entities.CallEntityAsync`.
- NEVER change a deployed version's call sequence (reorder/insert/remove activity or event calls). Ship `AgentOrchestrator_v2` side-by-side instead. (§8.1)
- The durable approval wait lives **here**, never in a hook. (§8.4, §11.11.1)
- Example shape: see `docs/durable-agent-spec.md` §8.2.
