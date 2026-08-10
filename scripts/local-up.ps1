#!/usr/bin/env pwsh
#Requires -Version 7.0
<#
.SYNOPSIS
    One-command local bring-up for HELM: emulators + config + build + launch.

.DESCRIPTION
    Verifies prerequisites, starts the Cosmos / Key Vault / Azurite emulators (via docker compose)
    and the Durable Task Scheduler emulator, scaffolds agent-ui/.env.local, restores and builds the
    backend, installs the client dependencies, and launches the API, Worker, and Vite dev server —
    each in its own window. See LOCAL_DEVELOPMENT.md for details.

.PARAMETER NoLaunch
    Bring up emulators and build, but do not start the API / Worker / UI processes.

.PARAMETER SkipBuild
    Skip `dotnet build` (dependencies are still restored). Useful for a faster restart.

.EXAMPLE
    ./scripts/local-up.ps1

.EXAMPLE
    ./scripts/local-up.ps1 -NoLaunch
#>
[CmdletBinding()]
param(
    [switch] $NoLaunch,
    [switch] $SkipBuild
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$RepoRoot = Split-Path -Parent $PSScriptRoot
$DurableAgent = Join-Path $RepoRoot 'durable-agent'
$AgentUi = Join-Path $RepoRoot 'agent-ui'
$ComposeFile = Join-Path $DurableAgent 'docker-compose.emulators.yml'

function Write-Step { param([string] $Message) Write-Host "==> $Message" -ForegroundColor Cyan }
function Write-Ok { param([string] $Message) Write-Host "    OK  $Message" -ForegroundColor Green }
function Write-Warn2 { param([string] $Message) Write-Host "    !   $Message" -ForegroundColor Yellow }

function Test-Command { param([string] $Name) [bool](Get-Command $Name -ErrorAction SilentlyContinue) }

function Test-PortOpen {
    param([int] $Port, [string] $TargetHost = 'localhost', [int] $TimeoutMs = 1000)
    $client = [System.Net.Sockets.TcpClient]::new()
    try {
        $async = $client.BeginConnect($TargetHost, $Port, $null, $null)
        if ($async.AsyncWaitHandle.WaitOne($TimeoutMs) -and $client.Connected) {
            $client.EndConnect($async); return $true
        }
        return $false
    }
    catch { return $false }
    finally { $client.Dispose() }
}

function Assert-Prerequisites {
    Write-Step 'Checking prerequisites'
    $missing = @()

    if (Test-Command 'docker') {
        try { docker info *> $null; Write-Ok 'Docker is running' }
        catch { $missing += 'Docker is installed but the daemon is not running. Start Docker Desktop and re-run.' }
    }
    else { $missing += 'Docker (https://docs.docker.com/get-docker/)' }

    if (Test-Command 'dotnet') {
        $sdks = & dotnet --list-sdks
        if ($sdks -match '^10\.') { Write-Ok '.NET 10 SDK found' }
        else { $missing += '.NET 10 SDK (https://dotnet.microsoft.com/download/dotnet/10.0)' }
    }
    else { $missing += '.NET 10 SDK (https://dotnet.microsoft.com/download/dotnet/10.0)' }

    if (Test-Command 'node') { Write-Ok "Node $(node -v) found" }
    else { $missing += 'Node.js 20+ (https://nodejs.org)' }

    # Copilot CLI is required by the Worker at runtime, but not to build — warn, don't block.
    if (Test-Command 'copilot') { Write-Ok 'GitHub Copilot CLI found' }
    else { Write-Warn2 "GitHub Copilot CLI not found. Install with 'npm install -g @github/copilot' and run 'copilot' once to sign in. The Worker needs it to run turns." }

    if ($missing.Count -gt 0) {
        Write-Host ''
        Write-Host 'Missing prerequisites:' -ForegroundColor Red
        $missing | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
        Write-Host ''
        throw 'Install the tools above (see LOCAL_DEVELOPMENT.md) and re-run.'
    }
}

function Start-Emulators {
    Write-Step 'Starting emulators (Cosmos / DTS / Key Vault / Azurite)'
    docker compose -f $ComposeFile up -d
    $composeExit = $LASTEXITCODE

    # Verify by port, not by compose exit code: an existing emulator (e.g. a standalone
    # 'dts-emulator' already bound to 8080) makes compose report a clash even though the
    # backend can still reach everything it needs.
    $required = [ordered]@{ 'DTS' = 8080; 'Cosmos' = 8081; 'Key Vault' = 8443; 'Azurite Blob' = 10000 }
    $down = @()
    foreach ($name in $required.Keys) {
        if (Test-PortOpen -Port $required[$name]) { Write-Ok "$name reachable on $($required[$name])" }
        else { $down += "$name (port $($required[$name]))" }
    }

    if ($down.Count -gt 0) {
        throw "Emulator(s) not reachable: $($down -join ', '). Inspect with 'docker ps' and 'docker compose -f `"$ComposeFile`" logs'."
    }

    if ($composeExit -ne 0) {
        Write-Warn2 "docker compose reported an error, but all required emulator ports are reachable — an existing container likely already owns one (e.g. a standalone 'dts-emulator' on 8080). Using the running emulators."
        docker rm -f helm-dts *> $null 2>&1   # drop the dangling compose container from the port clash
    }

    Write-Ok 'Emulators ready'
}

function Initialize-ClientEnv {
    Write-Step 'Preparing agent-ui configuration'
    $envLocal = Join-Path $AgentUi '.env.local'
    $envExample = Join-Path $AgentUi '.env.example'
    if (Test-Path $envLocal) {
        Write-Ok '.env.local already exists (left unchanged)'
    }
    else {
        Copy-Item $envExample $envLocal
        Write-Warn2 'Created agent-ui/.env.local from the example. Fill in your Entra values for UI sign-in (see LOCAL_DEVELOPMENT.md).'
    }
}

function Install-And-Build {
    Write-Step 'Installing client dependencies'
    Push-Location $AgentUi
    try {
        if (Test-Path (Join-Path $AgentUi 'node_modules')) { Write-Ok 'node_modules present (run "npm install" manually to update)' }
        else { npm install; Write-Ok 'npm install complete' }
    }
    finally { Pop-Location }

    Write-Step 'Restoring backend'
    Push-Location $DurableAgent
    try {
        dotnet restore
        Write-Ok 'dotnet restore complete'
        if (-not $SkipBuild) {
            Write-Step 'Building backend'
            dotnet build DurableAgent.slnx
            Write-Ok 'dotnet build complete'
        }
    }
    finally { Pop-Location }
}

function Start-App {
    Write-Step 'Launching API, Worker, and UI'

    $launches = @(
        @{ Title = 'HELM API'; Dir = $DurableAgent; Cmd = 'dotnet run --project src/Api' },
        @{ Title = 'HELM Worker'; Dir = $DurableAgent; Cmd = 'dotnet run --project src/Worker' },
        @{ Title = 'HELM UI'; Dir = $AgentUi; Cmd = 'npm run dev' }
    )

    foreach ($l in $launches) {
        $command = "Set-Location '$($l.Dir)'; Write-Host '[$($l.Title)]' -ForegroundColor Cyan; $($l.Cmd)"
        Start-Process pwsh -ArgumentList '-NoExit', '-Command', $command | Out-Null
        Write-Ok "Started $($l.Title)"
    }

    Write-Host ''
    Write-Host 'All processes launched. Open http://localhost:4173 once each window reports ready.' -ForegroundColor Green
    Write-Host 'Stop everything with: ./scripts/local-down.ps1' -ForegroundColor Green
}

# --- main ---
Assert-Prerequisites
Start-Emulators
Initialize-ClientEnv
Install-And-Build

if ($NoLaunch) {
    Write-Host ''
    Write-Host 'Emulators are up and the build is ready. Start the apps yourself, or re-run without -NoLaunch.' -ForegroundColor Green
}
else {
    Start-App
}
