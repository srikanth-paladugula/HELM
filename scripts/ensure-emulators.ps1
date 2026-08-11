#!/usr/bin/env pwsh
#Requires -Version 7.0
[CmdletBinding()]
param(
    [ValidateRange(1, 600)]
    [int] $TimeoutSeconds = 120,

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