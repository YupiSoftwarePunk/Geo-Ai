[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

# Detect a competing backend before changing running containers. Compose can
# reuse its own app container, but cannot share the port with Visual Studio.
$backendOwners = & docker ps --filter 'publish=5080' --format '{{.Label "com.docker.compose.project"}}/{{.Label "com.docker.compose.service"}}'
if ($LASTEXITCODE -ne 0) {
    throw 'Could not contact Docker. Start Docker Desktop and try again.'
}
if ($backendOwners | Where-Object { $_ -ne 'doc-reader/app' }) {
    throw 'Port 5080 is used by a container outside this Compose stack. Stop the Visual Studio container debugging session (or that container), then run ./start.ps1 again.'
}

& (Join-Path $PSScriptRoot 'setup-local.ps1')

$composeArgs = @('compose', '--project-directory', $PSScriptRoot,
    '--env-file', (Join-Path $PSScriptRoot '.env'), '-p', 'doc-reader')

# A previous Visual Studio proxy override must not route this stack back to
# the host. The frontend should reach the backend on the Compose network.
$previousBackendAddress = $env:FRONTEND_BACKEND_ADDRESS
try {
    $env:FRONTEND_BACKEND_ADDRESS = 'app:8080'
    & docker @composeArgs up -d --build --wait --wait-timeout 1800
    if ($LASTEXITCODE -ne 0) {
        throw 'The stack could not become ready. Check docker compose logs. The initial model download may take several minutes.'
    }
    & docker @composeArgs ps
    Write-Host 'All services are ready. Open the frontend using the port shown above (default http://localhost:3000).'
} finally {
    $env:FRONTEND_BACKEND_ADDRESS = $previousBackendAddress
}
