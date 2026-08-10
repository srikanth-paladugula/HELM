# Running HELM locally

This guide gets a new contributor from a fresh clone to a running **Durable Agent** backend
(`durable-agent/`) and **web client** (`agent-ui/`) — all against local emulators, with **no Azure
subscription required**.

There are two paths:

- **Quick start** — one script (PowerShell or Bash) checks prerequisites, starts the emulators, and
  launches everything. Start here.
- **Manual setup** — the same steps by hand, if you prefer to understand each piece or the script
  fails on your machine.

## What runs where

| Component | Command | URL / Port |
| --- | --- | --- |
| Web client (`agent-ui`) | `npm run dev` | <http://localhost:4173> (strict port — a registered Entra redirect URI) |
| Durable Agent API (`src/Api`) | `dotnet run --project src/Api` | <http://localhost:5052> (http), `https://localhost:7084` (https) |
| Durable Agent Worker (`src/Worker`) | `dotnet run --project src/Worker` | background worker (no HTTP) |
| Cosmos DB emulator | Docker | <https://localhost:8081> |
| Durable Task Scheduler (DTS) emulator | Docker | <http://localhost:8080> (dashboard `8082`) |
| Key Vault emulator (Lowkey Vault) | Docker | <https://localhost:8443> |
| Azurite (Blob) | Docker | <http://127.0.0.1:10000> |

The Worker launches the **GitHub Copilot CLI** (`copilot --acp --stdio`) as a child process and uses
your machine's ambient Copilot login — so the CLI must be installed and authenticated (see
[Prerequisites](#prerequisites)).

## Prerequisites

Install these once. The quick-start script checks for each and points you here if something is missing.

| Tool | Version | Windows (winget) | macOS (brew) | Linux |
| --- | --- | --- | --- | --- |
| **Docker Desktop / Engine** | latest | `winget install Docker.DockerDesktop` | `brew install --cask docker` | [Install Docker Engine](https://docs.docker.com/engine/install/) |
| **.NET SDK** | **10.0** | `winget install Microsoft.DotNet.SDK.10` | `brew install dotnet@10` | [Install .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0) |
| **Node.js** | 20+ (LTS) | `winget install OpenJS.NodeJS.LTS` | `brew install node` | [nodejs.org](https://nodejs.org) |
| **PowerShell** | 7+ | preinstalled / `winget install Microsoft.PowerShell` | `brew install --cask powershell` | [Install PowerShell](https://learn.microsoft.com/powershell/scripting/install/installing-powershell) |
| **GitHub Copilot CLI** | latest | `npm install -g @github/copilot` | `npm install -g @github/copilot` | `npm install -g @github/copilot` |

After installing the Copilot CLI, authenticate once so the Worker can reuse your login:

```pwsh
copilot            # follow the interactive GitHub sign-in, then exit
```

> The scripts here use **PowerShell 7 (`pwsh`)**, which runs on Windows, macOS, and Linux — so the
> same quick start works on every OS.

## Quick start

From the repository root, use whichever matches your shell:

```pwsh
# PowerShell 7 (Windows / macOS / Linux)
./scripts/local-up.ps1
```

```bash
# Bash (macOS / Linux / WSL / Git Bash)
./scripts/local-up.sh
```

The script:

1. Verifies Docker, .NET 10, Node, and the Copilot CLI are present.
2. Starts the Cosmos, DTS, Key Vault, and Azurite emulators via `docker compose`.
3. Creates `agent-ui/.env.local` from `.env.example` if it does not exist.
4. Runs `npm install` (client) and `dotnet restore` + `dotnet build` (backend).
5. Launches the API, Worker, and Vite dev server (the PowerShell script opens a window per process;
   the Bash script prints the three run commands to start yourself).

Open <http://localhost:4173> once all three are ready.

When you are done:

```pwsh
./scripts/local-down.ps1   # or: ./scripts/local-down.sh
```

Useful flags (PowerShell shown; Bash uses `--no-launch`, `--skip-build`, `--remove-data`):

```pwsh
./scripts/local-up.ps1 -NoLaunch     # bring up emulators + build, but don't start API/Worker/UI
./scripts/local-up.ps1 -SkipBuild    # skip dotnet build (faster restart)
./scripts/local-down.ps1 -RemoveData # also delete emulator containers + volumes (clean slate)
```

## Configure sign-in (Entra ID)

The web client signs in with **Entra ID** and the API validates the resulting JWT, so you need an
Entra app registration for the UI to reach the API. The emulators and the backend start without it,
but the UI will show a "sign-in not configured" state until you fill these in.

1. Copy the example env file (the script does this for you):

   ```pwsh
   Copy-Item agent-ui/.env.example agent-ui/.env.local
   ```

2. Edit `agent-ui/.env.local` with your app registration values:

   ```ini
   VITE_ENTRA_CLIENT_ID=<SPA app registration client id>
   VITE_ENTRA_TENANT_ID=<your tenant id, or "common">
   VITE_API_SCOPE=api://<api-app-registration-id>/access_as_user
   VITE_API_BASE_URL=http://localhost:5052
   ```

3. In the SPA app registration, add `http://localhost:4173` as a **Single-page application** redirect
   URI (the client port is pinned to `4173` for this reason).

The API's Entra `Authority`/`Audience` and the GitHub OAuth `ClientId`/`RedirectUri` live in
`durable-agent/src/Api/appsettings.Development.json`. For local backend-only testing you can leave
GitHub OAuth blank; it is only exercised by the account-linking flow.

## Manual setup

If you would rather not use the script:

```pwsh
# From the repo root

# 1. Start all emulators (Cosmos, DTS, Key Vault, Azurite).
docker compose -f durable-agent/docker-compose.emulators.yml up -d

# 2. Prepare the client config.
Copy-Item agent-ui/.env.example agent-ui/.env.local   # then edit it (see above)

# 3. Install + build.
Push-Location agent-ui; npm install; Pop-Location
Push-Location durable-agent; dotnet restore; dotnet build; Pop-Location

# 4. Run each in its own terminal:
#    Terminal A:
cd durable-agent; dotnet run --project src/Api
#    Terminal B:
cd durable-agent; dotnet run --project src/Worker
#    Terminal C:
cd agent-ui; npm run dev
```

In VS Code you can also use the built-in tasks: **Run Task → `run all`** starts the UI, API, and
Worker together (it depends on the `free-*-port` tasks to clear stale listeners first).

## Verify it works

- <http://localhost:4173> loads the client.
- API health: `curl http://localhost:5052/health` (or open it in a browser).
- DTS dashboard: <http://localhost:8082>.
- Cosmos data explorer: <https://localhost:8081/_explorer/index.html> (accept the self-signed cert).

## Troubleshooting

| Symptom | Fix |
| --- | --- |
| `docker: Cannot connect to the Docker daemon` | Start Docker Desktop / the Docker service and re-run. |
| Port already in use (`4173`, `5052`, `7084`, `8080`, `8081`) | Run `./scripts/local-down.ps1`, or use the VS Code `free-ports` task. |
| Cosmos cert errors from the SDK | Expected locally — the app sets `DisableServerCertificateValidation: true` for the emulator. In the browser, accept the cert once at <https://localhost:8081>. |
| Worker logs `Failed to start Copilot CLI 'copilot'` | Install the CLI (`npm install -g @github/copilot`) and run `copilot` once to sign in; ensure `copilot` is on your PATH. |
| UI shows "sign-in not configured" | Fill in `agent-ui/.env.local` and add the `4173` redirect URI (see [Configure sign-in](#configure-sign-in-entra-id)). |
| DTS emulator container name clash | `docker rm -f helm-dts` then re-run, or `./scripts/local-down.ps1 -RemoveData`. |

## Configuration reference

Backend settings resolve from `durable-agent/src/{Api,Worker}/appsettings.Development.json`. The
defaults there already target the local emulator endpoints in the table above, so a fresh clone needs
no backend edits to run locally.
