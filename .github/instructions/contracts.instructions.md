---
applyTo: "durable-agent/src/Contracts/**/*.cs"
---
# Contracts rules
- `record` types, immutable, `System.Text.Json` camelCase, nullable enabled.
- Field names are a contract consumed by code-gen and tests — do not rename without an architecture doc update + CODEOWNERS review.
- Anything that may exceed ~200 KB across a DTS boundary is a `PayloadRef`, not a raw string.
- Keep this project dependency-free.
