# Security Policy

## Reporting
Report vulnerabilities privately via GitHub Security Advisories (Security → Advisories → Report a vulnerability) or security@your-org. Do not open public issues for vulnerabilities.

## Automated security in this repo
- **CodeQL** (`.github/workflows/codeql.yml`, `security-extended`) on every PR + weekly.
- **Secret scanning + push protection** (enable in repo Settings → Code security).
- **Dependabot** (`.github/dependabot.yml`).
- **Copilot code review** security lens + the `security-agent` persona.

## Non-negotiable security invariants (see `.specify/memory/constitution.md`)
- Per-user GitHub token only in activity-local memory; never in inputs/status/entity/logs.
- No secrets in code/tests; Key Vault + Managed Identity only.
- High-impact tools gated by durable approval; tool responses audit-only.
