#!/usr/bin/env pwsh
#Requires -Version 7.0
<#
.SYNOPSIS
    Tear down the local HELM environment started by local-up.ps1.

.DESCRIPTION
    Stops the Cosmos / Key Vault / Azurite emulators and the Durable Task Scheduler emulator, and
    frees the dev ports (UI 4173, API 5052/7084). Emulator data is preserved unless -RemoveData is
    passed. This script does not stop the API/Worker/UI windows launched by local-up.ps1 — close
    those windows (or Ctrl+C in each) to stop the app processes.

.PARAMETER RemoveData
    Also remove the emulator containers and volumes for a clean slate (all local data is lost).

.EXAMPLE
    ./scripts/local-down.ps1

.EXAMPLE
    ./scripts/local-down.ps1 -RemoveData
#>
[CmdletBinding()]
param(
    [switch] $RemoveData
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$RepoRoot = Split-Path -Parent $PSScriptRoot
$DurableAgent = Join-Path $RepoRoot 'durable-agent'
$ComposeFile = Join-Path $DurableAgent 'docker-compose.emulators.yml'

function Write-Step { param([string] $Message) Write-Host "==> $Message" -ForegroundColor Cyan }
function Write-Ok { param([string] $Message) Write-Host "    OK  $Message" -ForegroundColor Green }

Write-Step 'Stopping emulators (Cosmos / DTS / Key Vault / Azurite)'
Write-Host '    !   DTS emulator orchestration history is in-memory and will be lost when it stops.' -ForegroundColor Yellow
if ($RemoveData) {
    docker compose -f $ComposeFile down -v
    Write-Ok 'Emulators removed (with volumes)'
}
else {
    docker compose -f $ComposeFile stop
    Write-Ok 'Emulators stopped'
}

Write-Step 'Freeing dev ports (4173, 5052, 7084)'
if ($IsWindows) {
    foreach ($port in 4173, 5052, 7084) {
        $owners = Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue |
            Select-Object -ExpandProperty OwningProcess -Unique
        foreach ($processId in $owners) {
            Stop-Process -Id $processId -Force -ErrorAction SilentlyContinue
            Write-Ok "Freed port $port (PID $processId)"
        }
    }
}
else {
    # Get-NetTCPConnection is Windows-only; close the API/Worker/UI terminal windows manually on macOS/Linux.
    Write-Ok 'Port cleanup skipped (non-Windows) — stop the API/Worker/UI processes in their terminals.'
}

Write-Host ''
Write-Host 'Local environment stopped.' -ForegroundColor Green
if (-not $RemoveData) {
    Write-Host 'Emulator data was preserved. Use -RemoveData for a clean slate.' -ForegroundColor Green
}
