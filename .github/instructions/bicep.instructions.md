---
applyTo: "durable-agent/infra/**"
---
# Infra rules
- One module per concern as documented in `docs/architecture/12-infra.md`. Managed Identity everywhere; no secrets in templates (Key Vault refs only).
- Private Endpoints for DTS, Key Vault, Blob, Web PubSub, App Insights. CLI service is internal-only, ≥2 replicas, Azure Files mount.
- Every documented setting must be wired as an environment variable or Key Vault reference. `bicep build infra/main.bicep` must pass.
