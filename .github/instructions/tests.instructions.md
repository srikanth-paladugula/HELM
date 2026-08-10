---
applyTo: "durable-agent/tests/**/*.cs"
---
# Test rules
- Use xUnit. Tests derive from documented component behavior; identify that behavior in the test name.
- Orchestrator tests assert **replay determinism** and version pinning.
- Cover: idempotency (no double `SendAndWait`), rehydration priming, token redaction, audit-only tool responses, hook deny→durable-approval, streaming deltas, compaction/checkpoint.
- CI enforces ≥70% line coverage (raise over time). Do not lower the threshold to make a build pass.
- Never put real secrets/tokens in fixtures.
