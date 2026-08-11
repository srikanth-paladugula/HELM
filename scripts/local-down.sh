#!/usr/bin/env bash
# Tear down the local HELM environment started by local-up.sh.
#
# Stops the Cosmos / DTS / Key Vault / Azurite emulators. Emulator data is preserved unless
# --remove-data is passed. Stop the API/Worker/UI by pressing Ctrl+C in their terminals.
#
# Usage:
#   ./scripts/local-down.sh                # stop emulators, keep data
#   ./scripts/local-down.sh --remove-data  # stop + delete containers and volumes
set -euo pipefail

REMOVE_DATA=0
for arg in "$@"; do
  case "$arg" in
    --remove-data) REMOVE_DATA=1 ;;
    *) echo "Unknown option: $arg" >&2; exit 2 ;;
  esac
done

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(dirname "$SCRIPT_DIR")"
COMPOSE_FILE="$REPO_ROOT/durable-agent/docker-compose.emulators.yml"

step() { printf '\033[36m==> %s\033[0m\n' "$1"; }
ok() { printf '\033[32m    OK  %s\033[0m\n' "$1"; }

step 'Stopping emulators (Cosmos / DTS / Key Vault / Azurite)'
warn 'DTS emulator orchestration history is in-memory and will be lost when it stops.'
if [ "$REMOVE_DATA" -eq 1 ]; then
  docker compose -f "$COMPOSE_FILE" down -v
  ok 'Emulators removed (with volumes)'
else
  docker compose -f "$COMPOSE_FILE" stop
  ok 'Emulators stopped'
fi

echo
printf '\033[32mLocal environment stopped.\033[0m\n'
if [ "$REMOVE_DATA" -eq 0 ]; then
  printf '\033[32mEmulator data was preserved. Use --remove-data for a clean slate.\033[0m\n'
fi
printf '\033[32mStop the API/Worker/UI with Ctrl+C in their terminals.\033[0m\n'
