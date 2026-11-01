[CmdletBinding()]
param(
    [switch]$OpenBrowser,
    [switch]$Public,
    [switch]$Cpu
)

$ErrorActionPreference = 'Stop'

if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
    throw 'Docker CLI was not found. Install Docker Desktop and reopen PowerShell.'
}

# Check the engine independently of container queries. Running `docker` alone
# only displays client help and does not establish an engine connection.
& docker info --format '{{.ServerVersion}}' | Out-Null
if ($LASTEXITCODE -ne 0) {
    throw 'Docker engine is unavailable. Check the Docker error above, start Docker Desktop, and run docker version to confirm a Server section appears.'
}

. (Join-Path $PSScriptRoot 'scripts/deployment-settings.ps1')
& (Join-Path $PSScriptRoot 'setup-local.ps1') -SkipDatabaseStart -Public:$Public -Cpu:$Cpu
$composeArgs = Get-DeploymentComposeArguments -Public:$Public -Cpu:$Cpu
$configuration = Read-DeploymentConfiguration $composeArgs
$hostname = [string]$configuration.services.frontend.environment.PUBLIC_HOST
$tlsMount = $configuration.services.frontend.volumes | Where-Object target -eq '/etc/nginx/tls'
foreach ($name in @('fullchain.pem', 'privkey.pem')) {
    if (-not (Test-Path -LiteralPath (Join-Path $tlsMount.source "live/$hostname/$name") -PathType Leaf)) {
        throw 'TLS files are missing. For local Windows development run: pwsh -NoProfile -File scripts/setup-local-https.ps1 -Trust. For LAN/public deployment follow docs/https.md.'
    }
}
& (Join-Path $PSScriptRoot 'setup-local.ps1') -Public:$Public -Cpu:$Cpu

# A previous Visual Studio proxy override must not route this stack back to
# the host. The frontend should reach the backend on the Compose network.
$previousBackendAddress = $env:FRONTEND_BACKEND_ADDRESS
try {
    $env:FRONTEND_BACKEND_ADDRESS = 'app:8080'
    & docker @composeArgs build
    if ($LASTEXITCODE -ne 0) {
        throw 'Application images could not be built. See the build error above. Containers have not been started by this step.'
    }
    & docker @composeArgs up -d --no-build --wait --wait-timeout 1800
    if ($LASTEXITCODE -ne 0) {
        & docker @composeArgs ps -a
        & docker @composeArgs logs --tail 80 app frontend
        throw 'The stack could not become ready. Check docker compose logs. The initial model download may take several minutes.'
    }
    & docker @composeArgs ps
    $httpsPort = [string]$configuration.services.frontend.environment.PUBLIC_HTTPS_PORT
    Write-Host "All services are ready. Open https://${hostname}:$httpsPort/"
    if ($OpenBrowser) {
        Start-Process -FilePath "https://${hostname}:$httpsPort/"
    }
} finally {
    $env:FRONTEND_BACKEND_ADDRESS = $previousBackendAddress
}
