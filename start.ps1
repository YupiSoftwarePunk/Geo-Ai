[CmdletBinding()]
param(
    [switch]$OpenBrowser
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

# Detect a competing backend before changing running containers. Compose can
# reuse its own app container, but cannot share the port with Visual Studio.
$backendContainers = @(& docker ps --filter 'publish=5080' --format '{{.ID}}')
if ($LASTEXITCODE -ne 0) {
    throw 'Docker engine is reachable, but listing containers on port 5080 failed. See the Docker error above.'
}
# Avoid quoted Go-template arguments, which Windows PowerShell 5.1 strips
# when passing arguments to native programs.
$composeBackends = @(& docker ps --filter 'publish=5080' --filter 'label=com.docker.compose.project=doc-reader' --filter 'label=com.docker.compose.service=app' --format '{{.ID}}')
if ($LASTEXITCODE -ne 0) {
    throw 'Docker engine is reachable, but identifying the Compose backend failed. See the Docker error above.'
}
if ($backendContainers | Where-Object { $_ -and $_ -notin $composeBackends }) {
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
    Write-Host 'All services are ready. Open the frontend using the port shown above (default http://localhost:3000).'
    if ($OpenBrowser) {
        $frontendAddress = & docker @composeArgs port frontend 80 | Select-Object -First 1
        if ($LASTEXITCODE -ne 0 -or $frontendAddress -notmatch ':(\d+)$') {
            throw 'Containers started, but the frontend port could not be detected. Open the port shown by docker compose ps.'
        }
        Start-Process -FilePath "http://localhost:$($Matches[1])"
    }
} finally {
    $env:FRONTEND_BACKEND_ADDRESS = $previousBackendAddress
}
