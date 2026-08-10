---
applyTo: "durable-agent/tests/**/*.cs"
---
# Test rules (spec §21)
- xUnit. Tests derive from the §21 acceptance criteria; cite the criterion in the test name/comment.
- Orchestrator tests assert **replay determinism** and version pinning (§21.2).
- Cover: idempotency (no double `SendAndWait`), rehydration priming, token redaction, audit-only tool responses, hook deny→durable-approval, streaming deltas, compaction/checkpoint.
- CI enforces ≥70% line coverage (raise over time). Do not lower the threshold to make a build pass.
- Never put real secrets/tokens in fixtures.
