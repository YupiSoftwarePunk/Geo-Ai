[CmdletBinding()]
param([switch]$Public)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'scripts/deployment-settings.ps1')
$composeArgs = Get-DeploymentComposeArguments -Public:$Public
& docker @composeArgs up -d --build --no-deps --wait --wait-timeout 120 frontend
if ($LASTEXITCODE -ne 0) { throw 'Frontend rebuild failed. Check Docker and the configured TLS files.' }
Write-Host 'HTTPS frontend is ready. Refresh its browser page.'
