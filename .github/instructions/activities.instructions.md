---
applyTo: "durable-agent/src/Worker/Activities/**/*.cs"
---
# Activity rules (spec §10)
- Activities own all I/O and non-determinism.
- `RunAgentTurn` is the ONLY Copilot caller (§10.1). Follow steps 1–14 exactly.
- The per-user GitHub token is fetched here from Key Vault by `oid` and stays **activity-local** — never returned in `TurnResult`, logged, or put in entity state. (§16, C5)
- Mutating activities (`ExecuteApprovedAction`, `IToolInvoker`) MUST be idempotent on a replay-stable key and pass it downstream. (§9.3, C2)
- Tool request/response bodies go to the **audit Blob / App Insights only** — never to `ConversationStateEntity`. (§15.4)
- Large outputs (>200 KB) are returned as `PayloadRef`. (§4.1)
