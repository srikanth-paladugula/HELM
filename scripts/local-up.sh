#!/usr/bin/env bash
# One-command local bring-up for HELM: emulators + config + build + launch.
#
# Verifies prerequisites, starts the Cosmos / DTS / Key Vault / Azurite emulators (via docker
# compose), scaffolds agent-ui/.env.local, restores and builds the backend, installs the client
# dependencies, and prints how to start the API, Worker, and UI. See LOCAL_DEVELOPMENT.md.
#
# Usage:
#   ./scripts/local-up.sh              # emulators + build, then print run commands
#   ./scripts/local-up.sh --no-launch  # emulators + build only
#   ./scripts/local-up.sh --skip-build # skip dotnet build
set -euo pipefail

NO_LAUNCH=0
SKIP_BUILD=0
for arg in "$@"; do
  case "$arg" in
    --no-launch) NO_LAUNCH=1 ;;
    --skip-build) SKIP_BUILD=1 ;;
    *) echo "Unknown option: $arg" >&2; exit 2 ;;
  esac
done

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(dirname "$SCRIPT_DIR")"
DURABLE_AGENT="$REPO_ROOT/durable-agent"
AGENT_UI="$REPO_ROOT/agent-ui"
COMPOSE_FILE="$DURABLE_AGENT/docker-compose.emulators.yml"

step() { printf '\033[36m==> %s\033[0m\n' "$1"; }
ok() { printf '\033[32m    OK  %s\033[0m\n' "$1"; }
warn() { printf '\033[33m    !   %s\033[0m\n' "$1"; }

assert_prerequisites() {
  step 'Checking prerequisites'
  local missing=()

  if command -v docker >/dev/null 2>&1; then
    if docker info >/dev/null 2>&1; then ok 'Docker is running'
    else missing+=('Docker is installed but the daemon is not running. Start Docker and re-run.'); fi
  else
    missing+=('Docker (https://docs.docker.com/get-docker/)')
  fi

  if command -v dotnet >/dev/null 2>&1 && dotnet --list-sdks | grep -q '^10\.'; then
    ok '.NET 10 SDK found'
  else
    missing+=('.NET 10 SDK (https://dotnet.microsoft.com/download/dotnet/10.0)')
  fi

  if command -v node >/dev/null 2>&1; then ok "Node $(node -v) found"
  else missing+=('Node.js 20+ (https://nodejs.org)'); fi

  if command -v copilot >/dev/null 2>&1; then ok 'GitHub Copilot CLI found'
  else warn "GitHub Copilot CLI not found. Install with 'npm install -g @github/copilot' and run 'copilot' once to sign in. The Worker needs it to run turns."; fi

  if [ ${#missing[@]} -gt 0 ]; then
    echo
    echo 'Missing prerequisites:' >&2
    for m in "${missing[@]}"; do echo "  - $m" >&2; done
    echo
    echo 'Install the tools above (see LOCAL_DEVELOPMENT.md) and re-run.' >&2
    exit 1
  fi
}

port_open() {
  # Returns success if a TCP connection to localhost:$1 opens (uses bash /dev/tcp).
  (exec 3<>"/dev/tcp/localhost/$1") >/dev/null 2>&1 && { exec 3>&- 3<&-; return 0; } || return 1
}

start_emulators() {
  step 'Starting emulators (Cosmos / DTS / Key Vault / Azurite)'
  local compose_exit=0
  docker compose -f "$COMPOSE_FILE" up -d || compose_exit=$?

  # Verify by port, not by compose exit code: an existing emulator (e.g. a standalone
  # 'dts-emulator' already bound to 8080) makes compose report a clash even though the
  # backend can still reach everything it needs.
  local names=(DTS Cosmos "Key Vault" "Azurite Blob")
  local ports=(8080 8081 8443 10000)
  local down=()
  for i in "${!ports[@]}"; do
    if port_open "${ports[$i]}"; then ok "${names[$i]} reachable on ${ports[$i]}"
    else down+=("${names[$i]} (port ${ports[$i]})"); fi
  done

  if [ ${#down[@]} -gt 0 ]; then
    echo "Emulator(s) not reachable: ${down[*]}. Inspect with 'docker ps' and 'docker compose -f \"$COMPOSE_FILE\" logs'." >&2
    exit 1
  fi

  if [ "$compose_exit" -ne 0 ]; then
    warn "docker compose reported an error, but all required emulator ports are reachable — an existing container likely already owns one (e.g. a standalone 'dts-emulator' on 8080). Using the running emulators."
    docker rm -f helm-dts >/dev/null 2>&1 || true
  fi

  ok 'Emulators ready'
}

init_client_env() {
  step 'Preparing agent-ui configuration'
  if [ -f "$AGENT_UI/.env.local" ]; then
    ok '.env.local already exists (left unchanged)'
  else
    cp "$AGENT_UI/.env.example" "$AGENT_UI/.env.local"
    warn 'Created agent-ui/.env.local from the example. Fill in your Entra values for UI sign-in (see LOCAL_DEVELOPMENT.md).'
  fi
}

install_and_build() {
  step 'Installing client dependencies'
  if [ -d "$AGENT_UI/node_modules" ]; then ok 'node_modules present (run "npm install" manually to update)'
  else (cd "$AGENT_UI" && npm install) && ok 'npm install complete'; fi

  step 'Restoring backend'
  (cd "$DURABLE_AGENT" && dotnet restore)
  ok 'dotnet restore complete'

  if [ "$SKIP_BUILD" -eq 0 ]; then
    step 'Building backend'
    (cd "$DURABLE_AGENT" && dotnet build DurableAgent.slnx)
    ok 'dotnet build complete'
  fi
}

print_run_commands() {
  cat <<EOF

$(printf '\033[32mEmulators are up and the build is ready.\033[0m')
Start each of these in its own terminal:

  # API
  (cd "$DURABLE_AGENT" && dotnet run --project src/Api)

  # Worker
  (cd "$DURABLE_AGENT" && dotnet run --project src/Worker)

  # UI
  (cd "$AGENT_UI" && npm run dev)

Then open http://localhost:4173
Stop everything with: ./scripts/local-down.sh
EOF
}

assert_prerequisites
start_emulators
init_client_env
install_and_build

if [ "$NO_LAUNCH" -eq 1 ]; then
  step 'Done (--no-launch): emulators up and build ready.'
else
  print_run_commands
fi
