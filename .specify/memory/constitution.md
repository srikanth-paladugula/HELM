# Durable Agent — Constitution

> **These are non-negotiable principles. They trump all other instructions, prompts, and agent defaults.**
> If a prompt, generated plan, or convenience conflicts with a principle below, the principle wins.
> Source of truth for behavior: `docs/durable-agent-spec.md`.

## I. The architectural invariant (never violate)
1. **The model never knows DTS exists; DTS never sees a tool call.** Tool calls happen *inside* the Copilot session (`SendAndWaitAsync`). The Durable Task Scheduler orchestrates the *outer plan* only. Telemetry is a read-only side channel — it observes tool calls, it never lets DTS execute one. (spec §1)
2. **Orchestrators are deterministic.** No `DateTime.UtcNow`, `Guid.NewGuid()`, network/disk I/O, `Task.Delay`, or env/config reads in orchestrator code. Use `ctx.CurrentUtcDateTime`, `ctx.NewGuid()`, `ctx.CreateTimer`, `CallActivity`. All non-determinism lives in activities/entities. (spec §8.2, §21.2)
3. **Never change a deployed orchestrator version's call sequence.** Ship `_v2` side-by-side; pin per conversation. (spec §8.1, D1)

## II. Security (never weaken)
4. **The per-user GitHub token lives only in activity-local memory.** Never in orchestrator/activity *inputs*, `customStatus`, entity state, logs, or telemetry. Only the Entra `oid` crosses boundaries. (spec §16, C5)
5. **Never commit secrets.** No tokens, connection strings, or keys in code, tests, or fixtures. Secrets come from Key Vault via Managed Identity.
6. **Tool responses are audit-only.** They go to the observability store (App Insights / audit Blob), never into `ConversationStateEntity`, never re-injected into context. (spec §15.4)
7. **High-impact (mutating) tools require a durable approval.** They are denied in-session and executed by the orchestrator after approval via `IToolInvoker` — never autonomously by the model. (spec §8.4, §11.11.1)

## III. Correctness
8. **Every mutating action is idempotent** — gated by a replay-stable `idempotencyKey`, with the key passed downstream. (spec §9.3, C2)
9. **Anything crossing a DTS boundary that may exceed ~200 KB is a `PayloadRef`** (inline-or-blob). (spec §4.1, C4)
10. **Durable entity state stays small** (well under 800 KB): summary + facts + a few recent turns. Never store full history or tool bodies. (spec §9.1)

## IV. Stack & quality (do not drift)
11. **Target .NET 10** (LTS). Nullable enabled; `record` types; `System.Text.Json` camelCase; warnings-as-errors.
12. **Tests are required.** New/changed behavior ships with xUnit tests derived from spec §21 acceptance criteria; CI enforces a coverage threshold.
13. **Docs evolve with code.** Any behavior change updates `docs/durable-agent-spec.md` (or the relevant doc) in the same PR.

## V. Boundaries (always / ask-first / never)
- **Always:** follow the spec section a task cites; keep the two-layer invariant (I.1); run build + tests before proposing a PR.
- **Ask first:** before changing a public contract in `Contracts`, an orchestrator call sequence, or anything under `infra/` or `.github/`.
- **Never:** put secrets/tool bodies in durable state or logs; make an orchestrator non-deterministic; execute a high-impact tool without the durable approval path; downgrade the target framework.

## Amendment
Changes to this constitution require a PR reviewed by CODEOWNERS for `.specify/` and a note in the PR description explaining why a principle changed.
