---
applyTo: "durable-agent/src/Worker/Activities/**/*.cs"
---
# Activity rules
- Activities own all I/O and non-determinism.
- `RunAgentTurn` is the ONLY Copilot caller. Follow the sequence documented in `docs/architecture/06-activities.md`.
- The per-user GitHub token is fetched here from Key Vault by `oid` and stays **activity-local** — never returned in `TurnResult`, logged, or put in entity state.
- Mutating activities (`ExecuteApprovedAction`, `IToolInvoker`) MUST be idempotent on a replay-stable key and pass it downstream.
- Tool request/response bodies go to the **audit Blob / App Insights only** — never to `ConversationStateEntity`.
- Large outputs (>200 KB) are returned as `PayloadRef`.
