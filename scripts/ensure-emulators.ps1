#!/usr/bin/env pwsh
#Requires -Version 7.0
[CmdletBinding()]
param(
    [ValidateRange(1, 600)]
    [int] $TimeoutSeconds = 120,

    [ValidateRange(1, 600)]
    [int] $DockerStartTimeoutSeconds = 120,

    [ValidateRange(1, 30)]
    [int] $PollIntervalSeconds = 2
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$RepoRoot = Split-Path -Parent $PSScriptRoot
$ComposeFile = Join-Path $RepoRoot 'durable-agent/docker-compose.emulators.yml'

function Test-PortOpen {
    param([int] $Port, [int] $TimeoutMs = 1000)

    $client = [System.Net.Sockets.TcpClient]::new()
    try {
        $connect = $client.BeginConnect('localhost', $Port, $null, $null)
        if ($connect.AsyncWaitHandle.WaitOne($TimeoutMs) -and $client.Connected) {
            $client.EndConnect($connect)
            return $true
        }

        return $false
    }
    catch {
        return $false
    }
    finally {
        $client.Dispose()
    }
}

function Test-CosmosReady {
    try {
        $response = Invoke-WebRequest -Uri 'http://localhost:8081/' -TimeoutSec 5 -SkipCertificateCheck
        return $response.StatusCode -ge 200 -and $response.StatusCode -lt 300
    }
    catch {
        return $false
    }
}

if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
    throw 'Docker is not installed or is not available on PATH. Install Docker Desktop, start it, and run the task again.'
}

docker info *> $null
if ($LASTEXITCODE -ne 0) {
    $dockerDesktopCandidates = @(
        (Join-Path $env:ProgramFiles 'Docker/Docker/Docker Desktop.exe'),
        (Join-Path $env:LOCALAPPDATA 'Docker/Docker Desktop.exe')
    )
    $dockerDesktop = $dockerDesktopCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1

    if (-not $dockerDesktop) {
        throw 'Docker is installed, but Docker Desktop could not be found. Start the Docker daemon and run the task again.'
    }

    Write-Host '==> Docker Desktop is installed but stopped; starting it now' -ForegroundColor Cyan
    Start-Process -FilePath $dockerDesktop

    $dockerDeadline = [DateTimeOffset]::UtcNow.AddSeconds($DockerStartTimeoutSeconds)
    do {
        Start-Sleep -Seconds $PollIntervalSeconds
        docker info *> $null
        if ($LASTEXITCODE -eq 0) {
            Write-Host '    OK  Docker Desktop Linux engine is running.' -ForegroundColor Green
            break
        }
    } while ([DateTimeOffset]::UtcNow -lt $dockerDeadline)

    if ($LASTEXITCODE -ne 0) {
        throw "Docker Desktop did not become ready within $DockerStartTimeoutSeconds seconds. Check Docker Desktop for startup errors and run the task again."
    }
}

Write-Host '==> Starting local emulators' -ForegroundColor Cyan
$dtsAlreadyReachable = Test-PortOpen -Port 8080
$services = @('cosmos', 'keyvault', 'azurite')

if ($dtsAlreadyReachable) {
    $composeDtsPort = docker port helm-dts 8080/tcp 2>$null
    if ([string]::IsNullOrWhiteSpace(($composeDtsPort -join ''))) {
        docker rm -f helm-dts *> $null
    }

    Write-Host '    OK  Using the DTS emulator already listening on port 8080.' -ForegroundColor Green
}
else {
    $services += 'dts'
}

docker compose -f $ComposeFile up -d @services
$composeExit = $LASTEXITCODE

$requiredPorts = [ordered]@{
    'DTS' = 8080
    'Cosmos' = 8081
    'Key Vault' = 8443
    'Azurite Blob' = 10000
}
$deadline = [DateTimeOffset]::UtcNow.AddSeconds($TimeoutSeconds)

do {
    $closedPorts = @($requiredPorts.GetEnumerator() | Where-Object { -not (Test-PortOpen -Port $_.Value) })
    $cosmosReady = $closedPorts.Count -eq 0 -and (Test-CosmosReady)

    if ($closedPorts.Count -eq 0 -and $cosmosReady) {
        if ($composeExit -ne 0) {
            Write-Warning 'docker compose reported an error, but the required emulator endpoints are ready.'
        }

        Write-Host '    OK  Emulators ready; Cosmos data plane is responding.' -ForegroundColor Green
        return
    }

    Start-Sleep -Seconds $PollIntervalSeconds
} while ([DateTimeOffset]::UtcNow -lt $deadline)

$unavailable = @($closedPorts | ForEach-Object { "$($_.Key) (port $($_.Value))" })
if (-not $cosmosReady) {
    $unavailable += 'Cosmos data plane (HTTP 8081)'
}

Write-Host 'Recent Cosmos emulator logs:' -ForegroundColor Yellow
docker logs --tail 30 helm-cosmos
throw "Emulator readiness timed out after $TimeoutSeconds seconds: $($unavailable -join ', '). If Cosmos logs show PostgreSQL=FAIL, recreate the local emulator with './scripts/local-down.ps1 -RemoveData'."