---
applyTo: "durable-agent/src/**/*.cs,durable-agent/infra/**/*.bicep"
---

# Documentation sync on every change

Every fix, behavior change, or new feature must update the documentation **in the same PR** as the
code. This is a constitution non-negotiable (§13, "Docs evolve with code") and is enforced by the
`docs-drift` CI gate, which fails a PR that touches `durable-agent/src/**` or `durable-agent/infra/**`
without a matching change under `durable-agent/docs/**`.

When you edit a source or infra file matched by this instruction, update **both** of the following as
applicable, before the change is considered done:

1. **The behavioral spec** — [durable-agent-spec.md](../../durable-agent/docs/durable-agent-spec.md).
   Update the section cited in the PR's `Spec ref: §` line so the spec matches the new behavior.
   Keep every `§x.y` cross-reference valid, and update the §17 traceability table and Appendix C open
   items when scope changes.
2. **The architecture docs** — follow [architecture-docs.instructions.md](./architecture-docs.instructions.md)
   for the per-path `docs/architecture/**` mapping (contracts, activities, orchestrators, infra, flows, etc.).

## What counts as a doc-worthy change

Update docs when you add/rename/remove a public interface, record, endpoint, entity op, activity, or
Bicep module; change a method's behavior, contract, or side-effects; change a security control,
approval-gate condition, or redaction rule; change a call sequence; or change an identifier/key/config
format.

## What does not need docs (use the `docs-not-needed` PR label)

Purely internal refactors with identical external behavior, test-only changes, and comment/formatting
edits do not need a doc change. For these, add the `docs-not-needed` label to the PR to skip the
`docs-drift` gate — do not fake a doc edit to get past it.

## How to update

1. Make the spec edit in place — do not add duplicate sections for things documented elsewhere.
2. Update prose, tables, code snippets, and Mermaid diagrams to match the new behavior exactly.
3. Validate with `markdownlint-cli2 "durable-agent/docs/**/*.md"`.
4. If the change is large or restructures the spec, route it through the `docs_agent` persona.
