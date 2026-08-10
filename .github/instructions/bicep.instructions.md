---
applyTo: "durable-agent/infra/**"
---
# Infra rules (spec §18, §19)
- One module per concern (§19 table). Managed Identity everywhere; no secrets in templates (Key Vault refs only).
- Private Endpoints for DTS, Key Vault, Blob, Web PubSub, App Insights. CLI service is internal-only, ≥2 replicas, Azure Files mount.
- Every §18 setting must be wired as env/Key Vault reference. `bicep build infra/main.bicep` must pass.
